# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
The media studio's own models over HTTP, on the GPU: a picture's background taken away
(BiRefNet lite), a text spoken in the voice of a short sample (Chatterbox), and music from
a description and lyrics (ACE-Step). On the CPU (small): who spoke (Chatterbox's voice
encoder) and where the things named are in a picture (CLIPSeg).

    GET  /health                          what is there, what is loaded, the GPU's free memory
    POST /v1/unload                       its models unloaded now (the app gives the GPU back to the chat models)
    POST /v1/cutout   a picture's bytes   -> image/png, its background transparent
    POST /v1/speak    {"text", "voice", "exaggeration"}                  -> audio/mpeg
    POST /v1/music    {"prompt", "lyrics", "seconds", "steps", "seed"}    -> audio/mpeg
    POST /v1/pixels   {"op", "pictures": [base64...], "params": {...}}    -> image/png: a picture worked on, no model (pixels.py)
    POST /v1/3d       {"image", "model", "faces", "seed"}                 -> model/gltf-binary: the object in the picture
    POST /v1/3d/refine {"glb", "image", "engine", "faces", "seed"}       -> model/gltf-binary: the model's shape made finer from a picture of it
    POST /v1/speakers {"audio", "segments": [[start, end]...], "speakers"} -> {"speakers": [n...], "count"}: who spoke each
    POST /v1/segment  {"picture", "labels": [...]}  -> {"masks": [png...], "strength": [...]}: where each thing is in a picture (scores, -10 to 6)

The weights are read from the model library (STUDIO_DIR), which the app fills
(src/Llm.Api/Models/MediaModels.cs); nothing is fetched here (HF_HUB_OFFLINE). One model
works at a time; it is loaded when first asked for (another one is unloaded first) and
unloaded once unused for IDLE seconds, so the GPU goes back to the chat models. A model
that does not fit in the GPU's free memory is refused (503) with what it needs.
"""
from __future__ import annotations

import base64
import gc
import io
import os
import re
import tempfile
import threading
import time
import traceback

import numpy as np
import soundfile as sf
import torch
from fastapi import FastAPI, Request
from fastapi.concurrency import run_in_threadpool
from fastapi.responses import JSONResponse, Response
from PIL import Image

import pixels
import refine_3d
import three_d

STUDIO_DIR = os.environ.get("STUDIO_DIR", "/models/studio")
IDLE = float(os.environ.get("STUDIO_IDLE", "180"))
DEVICE = "cuda" if torch.cuda.is_available() else "cpu"

# Each model's folder, the files it needs (a ".part" is not one yet), and the GPU memory it takes as it works, in MB.
MODELS = {
    "cutout": ("birefnet-lite", ["model.safetensors", "birefnet.py", "BiRefNet_config.py", "config.json"], 1800),
    "voice": ("chatterbox", ["t3_cfg.safetensors", "s3gen.safetensors", "ve.safetensors", "tokenizer.json", "conds.pt"], 4500),
    "music": ("ace-step", ["ace_step_transformer/diffusion_pytorch_model.safetensors", "music_dcae_f8c8/diffusion_pytorch_model.safetensors",
                           "music_vocoder/diffusion_pytorch_model.safetensors", "umt5-base/model.safetensors"], 10000),
    # On the CPU, loaded apart from the others (not one of the GPU's turns).
    "segment": ("clipseg", ["model.safetensors", "config.json", "preprocessor_config.json", "vocab.json", "merges.txt", "tokenizer_config.json"], 0),
}

# 3D from a picture (three_d.py): the engines this image has code for, and the files each needs in a model's folder. The models are the
# app's (Admin → Models → 3D models): each names its engine and its folder in the library, which is loaded under "3d:" and the folder.
ENGINES_3D = {
    "triposr": ["config.yaml", "model.ckpt", "dino/config.json"],
    # Works on a 3D model already made (refine_3d.py).
    "detailgen3d": ["model_index.json", "transformer/config.json", "transformer/diffusion_pytorch_model.safetensors", "vae/config.json", "vae/diffusion_pytorch_model.safetensors",
                    "image_encoder_1/config.json", "image_encoder_1/model.safetensors", "feature_extractor_1/preprocessor_config.json"],
    "triposg": ["model_index.json", "transformer/diffusion_pytorch_model.safetensors", "vae/diffusion_pytorch_model.safetensors",
                "image_encoder_dinov2/model.safetensors", "feature_extractor_dinov2/preprocessor_config.json", "scheduler/scheduler_config.json"],
}
# The engines that make a finer model of one already made; the others make one from a picture.
REFINERS = ("detailgen3d",)
LIBRARY_DIR = os.path.dirname(STUDIO_DIR.rstrip("/"))
# Each 3D model's (engine, folder path, GPU memory MB), by its loaded name; set as it is asked for.
_specs: dict[str, tuple[str, str, int]] = {}

MAX_PICTURE = 30 * 1024 * 1024
MAX_SIDE = 6000
MAX_MESH = 200 * 1024 * 1024
MAX_TEXT = 3000
MAX_VOICE = 12 * 1024 * 1024
MAX_SECONDS = 240
MAX_LYRICS = 6000

app = FastAPI(title="studio", docs_url=None, redoc_url=None)
_lock = threading.Lock()
_loaded: dict[str, object] = {}
_used = time.monotonic()


class Refused(Exception):
    def __init__(self, status: int, message: str):
        super().__init__(message)
        self.status = status


def _dir(kind: str) -> str:
    return _specs[kind][1] if kind in _specs else os.path.join(STUDIO_DIR, MODELS[kind][0])


def _files(kind: str) -> list[str]:
    return ENGINES_3D[_specs[kind][0]] if kind in _specs else MODELS[kind][1]


def _present(kind: str) -> bool:
    return all(os.path.isfile(os.path.join(_dir(kind), f)) for f in _files(kind))


def _free_mb() -> int | None:
    if DEVICE != "cuda":
        return None
    free, _ = torch.cuda.mem_get_info()
    return free // (1024 * 1024)


def _least_busy() -> None:
    """The GPU the next model loads on: the one with the most free memory, not CUDA's first (where it would sit on every machine)."""
    if DEVICE == "cuda":
        torch.cuda.set_device(max(range(torch.cuda.device_count()), key=lambda i: torch.cuda.mem_get_info(i)[0]))


def _unload(kind: str) -> None:
    _loaded.pop(kind, None)
    gc.collect()
    if DEVICE == "cuda":
        torch.cuda.empty_cache()


def _load(kind: str):
    """The model, loaded when it is not (any other unloaded first: one at a time). Called under the lock."""
    if kind in _loaded:
        return _loaded[kind]
    if not _present(kind):
        raise Refused(503, f"The {kind.removeprefix('3d:')} model is not in the library yet (Admin → Models → default models downloads it).")
    for other in list(_loaded):
        _unload(other)
    need = _specs[kind][2] if kind in _specs else MODELS[kind][2]
    _least_busy()
    free = _free_mb()
    if free is not None and free < need:
        raise Refused(503, f"The GPU has {free:,} MB free; this needs about {need:,} MB. Try again when the chat models have made room.")
    path = _dir(kind)
    if kind == "cutout":
        from transformers import AutoModelForImageSegmentation
        model = AutoModelForImageSegmentation.from_pretrained(path, trust_remote_code=True).to(DEVICE).eval()
        if DEVICE == "cuda":
            model.half()
    elif kind in _specs:
        engine = _specs[kind][0]
        model = refine_3d.Refiner(path, DEVICE) if engine in REFINERS else three_d.load(engine, path, DEVICE)
    elif kind == "voice":
        from chatterbox.tts import ChatterboxTTS
        model = ChatterboxTTS.from_local(path, DEVICE)
        # Its own voice, for speaking without a sample: a person's sample is never kept for the next one.
        model.default_conds = model.conds
    else:
        import torchaudio
        from acestep.pipeline_ace_step import ACEStepPipeline

        # ACE-Step saves its music with torchaudio, which now writes through TorchCodec (it needs FFmpeg's libraries): soundfile instead.
        torchaudio.save = lambda path, src, sample_rate, **_: sf.write(path, src.float().cpu().numpy().T, sample_rate)
        # It goes on cuda:{device_id} (0 unless told), not on the current device: told the one _least_busy chose.
        model = ACEStepPipeline(checkpoint_dir=path, dtype="bfloat16" if DEVICE == "cuda" else "float32", torch_compile=False, cpu_offload=False,
                                device_id=torch.cuda.current_device() if DEVICE == "cuda" else 0)
    _loaded[kind] = model
    return model


def _idle_unloader() -> None:
    while True:
        time.sleep(15)
        if _loaded and time.monotonic() - _used > IDLE and _lock.acquire(blocking=False):
            try:
                for kind in list(_loaded):
                    _unload(kind)
            finally:
                _lock.release()


threading.Thread(target=_idle_unloader, daemon=True).start()


def _work(kind: str, run):
    """One piece of work at a time, with its model loaded; the time it was last used kept for unloading it."""
    global _used
    with _lock:
        try:
            model = _load(kind)
            with torch.inference_mode():
                return run(model)
        finally:
            _used = time.monotonic()


def _work3d(kind: str, spec: tuple[str, str, int], run):
    """A 3D model's turn: what the app says it is (engine, folder, memory) kept for loading it, and unloaded if its engine changed."""
    with _lock:
        if kind in _loaded and _specs.get(kind, (None,))[0] != spec[0]:
            _unload(kind)
        _specs[kind] = spec
    return _work(kind, run)


def _error(status: int, message: str) -> JSONResponse:
    return JSONResponse({"error": message}, status_code=status)


def _mp3(wave: np.ndarray, rate: int) -> bytes:
    out = io.BytesIO()
    sf.write(out, wave, rate, format="MP3")
    return out.getvalue()


@app.get("/health")
def health():
    return {
        "ok": True,
        "device": DEVICE,
        "free_mb": _free_mb(),
        "models": {k: _present(k) for k in MODELS},
        "engines3d": list(ENGINES_3D),
        "loaded": list(_loaded),
    }


@app.post("/v1/unload")
def unload():
    with _lock:
        for kind in list(_loaded):
            _unload(kind)
    return {"loaded": []}


@app.exception_handler(Refused)
async def refused(_: Request, e: Refused):
    return _error(e.status, str(e))


def _alpha(rgb: Image.Image) -> Image.Image:
    """What of a picture is its object (BiRefNet lite): white where it is, black behind it."""

    def run(model):
        x = torch.from_numpy(np.asarray(rgb.resize((1024, 1024), Image.BILINEAR), dtype=np.float32) / 255.0)
        x = (x - torch.tensor([0.485, 0.456, 0.406])) / torch.tensor([0.229, 0.224, 0.225])
        x = x.permute(2, 0, 1).unsqueeze(0).to(DEVICE)
        if DEVICE == "cuda":
            x = x.half()
        mask = model(x)[-1].sigmoid()[0, 0].float().cpu().numpy()
        return Image.fromarray((mask * 255).clip(0, 255).astype(np.uint8)).resize(rgb.size, Image.BILINEAR)

    return _work("cutout", run)


@app.post("/v1/cutout")
async def cutout(request: Request):
    body = await request.body()
    if not body or len(body) > MAX_PICTURE:
        return _error(400, "Send a picture of at most 30 MB.")
    try:
        picture = Image.open(io.BytesIO(body))
        picture.load()
    except Exception:
        return _error(400, "This is not a picture this reads (PNG, JPEG, WebP).")
    if max(picture.size) > MAX_SIDE:
        return _error(400, f"The picture is larger than {MAX_SIDE} pixels a side.")
    rgb = picture.convert("RGB")

    alpha = await run_in_threadpool(_alpha, rgb)
    out = rgb.copy()
    out.putalpha(alpha)
    png = io.BytesIO()
    out.save(png, "PNG", optimize=False, compress_level=6)
    return Response(png.getvalue(), media_type="image/png")


@app.post("/v1/pixels")
async def pictures_work(request: Request):
    """The node studio's picture work: no model and no GPU, so it waits for nobody's turn."""
    try:
        body = await request.json()
        op, params = str(body["op"]), dict(body.get("params") or {})
        raw = [base64.b64decode(p, validate=False) for p in body["pictures"]]
        assert 1 <= len(raw) <= 4 and all(0 < len(r) <= MAX_PICTURE for r in raw)
    except Exception:
        return _error(400, "Send JSON: op, pictures (1 to 4, base64, each at most 30 MB) and params.")
    opened = []
    for r in raw:
        try:
            picture = Image.open(io.BytesIO(r))
            if max(picture.size) > pixels.MAX_OUT:
                return _error(400, f"A picture is larger than {pixels.MAX_OUT} pixels a side.")
            picture.load()
        except Exception:
            return _error(400, "This is not a picture this reads (PNG, JPEG, WebP).")
        opened.append(picture)

    def work() -> bytes:
        out = io.BytesIO()
        pixels.apply(op, opened, params).save(out, "PNG", compress_level=6)
        return out.getvalue()

    try:
        return Response(await run_in_threadpool(work), media_type="image/png")
    except pixels.Bad as e:
        return _error(400, str(e))


def _asked3d(body: dict, engines) -> tuple[str, tuple[str, str, int], int, int]:
    """Which 3D model is asked for (its loaded name, and engine, folder and memory), the most faces and the seed; Refused when one is not right."""
    engine = body.get("engine") or ("triposg" if "triposg" in engines else engines[0])
    folder = os.path.normpath(str(body.get("folder") or "studio/" + engine))
    try:
        need = int(body.get("gpu_mb") or 6500)
        faces = min(max(int(body.get("faces") or 200_000), 1_000), 1_000_000)
        seed = int(body["seed"]) if body.get("seed") is not None else 42
    except (TypeError, ValueError):
        raise Refused(400, "gpu_mb, faces and seed are whole numbers.") from None
    if engine not in engines:
        raise Refused(400, f"The engine is one of: {', '.join(engines)}.")
    path = os.path.realpath(os.path.join(LIBRARY_DIR, folder))
    if not folder.startswith("studio" + os.sep) or not path.startswith(os.path.realpath(STUDIO_DIR) + os.sep):
        raise Refused(400, "The folder is in the model library, under studio/.")
    return "3d:" + folder, (engine, path, need), faces, seed % 2**32


async def _object_in(encoded) -> Image.Image:
    """A picture sent as base64, its background taken away (one that comes without is used as it is)."""
    try:
        raw = base64.b64decode(encoded or "", validate=False)
    except Exception:
        raw = b""
    if not raw or len(raw) > MAX_PICTURE:
        raise Refused(400, "Send a picture of at most 30 MB (image, base64).")
    try:
        picture = Image.open(io.BytesIO(raw))
        picture.load()
    except Exception:
        raise Refused(400, "This is not a picture this reads (PNG, JPEG, WebP).") from None
    if max(picture.size) > MAX_SIDE:
        raise Refused(400, f"The picture is larger than {MAX_SIDE} pixels a side.")
    picture = picture.convert("RGBA")
    picture.thumbnail((2048, 2048))
    if np.asarray(picture)[:, :, 3].min() > 250:
        picture.putalpha(await run_in_threadpool(_alpha, picture.convert("RGB")))
    return picture


async def _body(request: Request) -> dict:
    try:
        body = await request.json()
        assert isinstance(body, dict)
        return body
    except Exception:
        raise Refused(400, "Send JSON.") from None


@app.post("/v1/3d")
async def model3d(request: Request):
    body = await _body(request)
    kind, spec, faces, seed = _asked3d(body, [e for e in ENGINES_3D if e not in REFINERS])
    picture = await _object_in(body.get("image"))
    try:
        glb, count = await run_in_threadpool(_work3d, kind, spec, lambda model: three_d.make(spec[0], model, picture, DEVICE, faces, seed))
    except ValueError as e:
        return _error(422, str(e))
    return Response(glb, media_type="model/gltf-binary", headers={"X-Faces": str(count)})


@app.post("/v1/3d/refine")
async def model_refine(request: Request):
    body = await _body(request)
    kind, spec, faces, seed = _asked3d(body, list(REFINERS))
    try:
        first = base64.b64decode(body.get("glb") or "", validate=False)
    except Exception:
        first = b""
    if not first or len(first) > MAX_MESH:
        return _error(400, "Send the 3D model (glb, base64), of at most 200 MB.")
    picture = await _object_in(body.get("image"))
    try:
        glb, count = await run_in_threadpool(_work3d, kind, spec, lambda model: refine_3d.refine(model, first, picture, faces, seed))
    except ValueError as e:
        return _error(422, str(e))
    return Response(glb, media_type="model/gltf-binary", headers={"X-Faces": str(count)})


@app.post("/v1/3d/print")
async def model_print(request: Request):
    """A GLB as an STL to print: its longest side the length asked (mm), Z up, standing on the plate."""
    try:
        body = await request.json()
        raw = base64.b64decode(body.get("glb") or "", validate=False)
        millimetres = min(max(int(body.get("millimetres") or 100), 10), 1000)
        import trimesh

        mesh = trimesh.load(io.BytesIO(raw), file_type="glb", force="mesh")
        assert len(mesh.faces)
    except Exception:
        return _error(400, "Send JSON: glb (base64) and millimetres.")
    mesh.apply_transform(trimesh.transformations.rotation_matrix(np.pi / 2, [1, 0, 0]))
    mesh.apply_scale(millimetres / float(max(mesh.extents)))
    mesh.apply_translation([-mesh.centroid[0], -mesh.centroid[1], -mesh.bounds[0][2]])
    trimesh.repair.fill_holes(mesh)
    out = io.BytesIO()
    mesh.export(out, file_type="stl")
    return Response(out.getvalue(), media_type="model/stl")


# Who spoke: each part's voice as Chatterbox's voice encoder hears it (on the CPU: it is small), the parts grouped by how
# alike their voices are. Parts shorter than SHORTEST take their neighbour's speaker; the voices are told apart by the parts
# of STEADY or longer (a short part's voice print wanders: "Thanks, Ana." alone looked like a third person), and every other
# part takes the voice it is nearest; farther apart than DIFFERENT, two voices.
SHORTEST = 0.8
STEADY = 1.6
DIFFERENT = 0.17
MAX_SEGMENTS = 3000
_encoder = None
_encoder_lock = threading.Lock()


def _voices():
    global _encoder
    with _encoder_lock:
        if _encoder is None:
            path = os.path.join(_dir("voice"), "ve.safetensors")
            if not os.path.isfile(path):
                raise Refused(503, "The voice model is not in the library yet (Admin → Models → default models downloads it).")
            from chatterbox.models.voice_encoder import VoiceEncoder
            from safetensors.torch import load_file
            encoder = VoiceEncoder()
            encoder.load_state_dict(load_file(path))
            _encoder = encoder.eval()
        return _encoder


def label_speakers(segments, embed, most=None):
    """Each part's speaker, numbered from 0 in the order they first speak. embed(indices) gives the voice prints of those parts."""
    from scipy.cluster.hierarchy import fcluster, linkage

    n = len(segments)
    heard = [i for i, (a, b) in enumerate(segments) if b - a >= SHORTEST]
    steady = [i for i in heard if segments[i][1] - segments[i][0] >= STEADY]
    if len(steady) < 2:
        # Few long parts: told apart by what there is.
        steady = heard
    labels = [None] * n
    if len(steady) >= 2:
        prints = np.asarray(embed(heard), dtype=np.float64)
        prints = prints / np.linalg.norm(prints, axis=1, keepdims=True)
        at = {i: k for k, i in enumerate(heard)}
        grouped = prints[[at[i] for i in steady]]
        tree = linkage(grouped, method="average", metric="cosine")
        groups = fcluster(tree, t=most, criterion="maxclust") if most else fcluster(tree, t=DIFFERENT, criterion="distance")
        voices = sorted(set(int(g) for g in groups))
        centres = np.stack([grouped[groups == g].mean(axis=0) for g in voices])
        centres = centres / np.linalg.norm(centres, axis=1, keepdims=True)
        for i in heard:
            labels[i] = voices[int(np.argmax(centres @ prints[at[i]]))]
        # Numbered in the order they first speak.
        order = {}
        for i in range(n):
            if labels[i] is not None:
                labels[i] = order.setdefault(labels[i], len(order))
    elif heard:
        for i in heard:
            labels[i] = 0
    # A short part: its neighbour's speaker (the one before, else the one after).
    for i in range(n):
        if labels[i] is None:
            before = next((labels[j] for j in range(i - 1, -1, -1) if labels[j] is not None), None)
            after = next((labels[j] for j in range(i + 1, n) if labels[j] is not None), None)
            labels[i] = before if before is not None else (after if after is not None else 0)
    return labels


@app.post("/v1/speakers")
async def speakers(request: Request):
    try:
        body = await request.json()
        raw = base64.b64decode(body.get("audio") or "", validate=False)
        segments = [(float(s[0]), float(s[1])) for s in body.get("segments") or []]
    except Exception:
        return _error(400, "Send JSON: audio (base64) and segments ([start, end] in seconds).")
    if not raw or not segments or len(segments) > MAX_SEGMENTS:
        return _error(400, f"Send the sound and 1 to {MAX_SEGMENTS:,} segments.")
    most = body.get("speakers")
    try:
        wave, rate = sf.read(io.BytesIO(raw), dtype="float32", always_2d=False)
    except Exception:
        return _error(400, "The sound is not one this reads (MP3, WAV, FLAC, OGG).")
    if wave.ndim > 1:
        wave = wave.mean(axis=1)
    import librosa

    if rate != 16000:
        wave, rate = librosa.resample(wave, orig_sr=rate, target_sr=16000), 16000

    def embed(indices):
        parts = [wave[int(segments[i][0] * rate):int(segments[i][1] * rate)] for i in indices]
        with torch.inference_mode():
            return _voices().embeds_from_wavs(parts, sample_rate=rate)

    labels = await run_in_threadpool(label_speakers, segments, embed, int(most) if most else None)
    return {"speakers": labels, "count": (max(labels) + 1) if labels else 0}


# Where the things named are in a picture (CLIPSeg, on the CPU): one map per name of the model's score at each point, from
# LOW (black) to HIGH (white) on the same scale for every name, so names can be compared point by point; and its best score.
MAX_LABELS = 12
LOW, HIGH = -10.0, 6.0
_segmenter = None
_segmenter_lock = threading.Lock()


def _segment_model():
    global _segmenter
    with _segmenter_lock:
        if _segmenter is None:
            if not _present("segment"):
                raise Refused(503, "The segmenting model is not in the library yet (Admin → Models → default models downloads it).")
            from transformers import CLIPSegForImageSegmentation, CLIPSegProcessor
            _segmenter = (CLIPSegProcessor.from_pretrained(_dir("segment")), CLIPSegForImageSegmentation.from_pretrained(_dir("segment")).eval())
        return _segmenter


@app.post("/v1/segment")
async def segment(request: Request):
    try:
        body = await request.json()
        raw = base64.b64decode(body.get("picture") or "", validate=False)
        labels = [str(x)[:200] for x in body.get("labels") or [] if str(x).strip()]
    except Exception:
        return _error(400, "Send JSON: picture (base64) and labels (what to find).")
    if not raw or len(raw) > MAX_PICTURE or not 1 <= len(labels) <= MAX_LABELS:
        return _error(400, f"Send a picture of at most 30 MB and 1 to {MAX_LABELS} labels.")
    try:
        picture = Image.open(io.BytesIO(raw)).convert("RGB")
    except Exception:
        return _error(400, "This is not a picture this reads (PNG, JPEG, WebP).")
    def find():
        processor, model = _segment_model()
        with _segmenter_lock, torch.inference_mode():
            x = processor(text=labels, images=[picture] * len(labels), padding=True, return_tensors="pt")
            return model(**x).logits.float().numpy()

    logits = await run_in_threadpool(find)
    if logits.ndim == 2:
        logits = logits[None]
    masks, strength = [], []
    for z in logits:
        png = io.BytesIO()
        Image.fromarray((np.clip((z - LOW) / (HIGH - LOW), 0, 1) * 255).round().astype(np.uint8)).save(png, "PNG")
        masks.append(base64.b64encode(png.getvalue()).decode())
        strength.append(round(float(z.max()), 3))
    return {"masks": masks, "strength": strength}


_SENTENCE = re.compile(r"(?<=[.!?…])\s+")


def _pieces(text: str, most: int = 280) -> list[str]:
    """The text in pieces the voice model reads well: sentences, put together up to a few hundred characters."""
    pieces, now = [], ""
    for sentence in _SENTENCE.split(text.strip()):
        while len(sentence) > most:
            cut = sentence.rfind(" ", 0, most)
            cut = most if cut < most // 2 else cut
            if now:
                pieces.append(now)
                now = ""
            pieces.append(sentence[:cut].strip())
            sentence = sentence[cut:].strip()
        if now and len(now) + 1 + len(sentence) > most:
            pieces.append(now)
            now = sentence
        else:
            now = f"{now} {sentence}".strip()
    if now:
        pieces.append(now)
    return [p for p in pieces if p]


@app.post("/v1/speak")
async def speak(request: Request):
    try:
        body = await request.json()
    except Exception:
        return _error(400, "Send JSON: text, and voice (a sample, base64).")
    text = str(body.get("text") or "").strip()
    if not text or len(text) > MAX_TEXT:
        return _error(400, f"Say what to speak, in at most {MAX_TEXT:,} characters.")
    exaggeration = min(1.5, max(0.25, float(body.get("exaggeration") or 0.5)))
    # How closely it keeps to the voice's pace (lower: slower), and how much each take differs.
    cfg_weight = min(1.0, max(0.2, float(body.get("cfg_weight") or 0.5)))
    temperature = min(1.3, max(0.3, float(body.get("temperature") or 0.8)))
    sample = None
    if body.get("voice"):
        try:
            raw = base64.b64decode(body["voice"], validate=False)
        except Exception:
            return _error(400, "The voice sample is not base64.")
        if len(raw) > MAX_VOICE:
            return _error(400, "The voice sample is larger than 12 MB: a few seconds to a minute is enough.")
        try:
            wave, rate = sf.read(io.BytesIO(raw), dtype="float32", always_2d=False)
        except Exception:
            return _error(400, "The voice sample is not a sound this reads (MP3, WAV, FLAC, OGG).")
        if wave.ndim > 1:
            wave = wave.mean(axis=1)
        if len(wave) < rate * 3:
            return _error(400, "The voice sample is shorter than 3 seconds: record at least 5 to 10 seconds of speech.")
        sample = (wave[: rate * 40], rate)

    def run(model):
        path = None
        try:
            model.conds = model.default_conds
            if sample is not None:
                handle, path = tempfile.mkstemp(suffix=".wav")
                os.close(handle)
                sf.write(path, sample[0], sample[1])
                model.prepare_conditionals(path, exaggeration=exaggeration)
            elif model.conds is None:
                raise Refused(400, "Give a voice sample to speak in.")
            parts = []
            gap = np.zeros(int(model.sr * 0.18), dtype=np.float32)
            for piece in _pieces(text):
                wav = model.generate(piece, exaggeration=exaggeration, cfg_weight=cfg_weight, temperature=temperature)
                parts.extend([wav.squeeze(0).float().cpu().numpy(), gap])
            return np.concatenate(parts[:-1]) if parts else gap, model.sr
        finally:
            model.conds = model.default_conds
            if path:
                os.remove(path)

    wave, rate = await run_in_threadpool(_work, "voice", run)
    return Response(_mp3(wave, rate), media_type="audio/mpeg", headers={"X-Seconds": f"{len(wave) / rate:.2f}"})


@app.post("/v1/music")
async def music(request: Request):
    try:
        body = await request.json()
    except Exception:
        return _error(400, "Send JSON: prompt, lyrics, seconds.")
    prompt = str(body.get("prompt") or "").strip()
    lyrics = str(body.get("lyrics") or "").strip() or "[instrumental]"
    if not prompt or len(prompt) > 1000:
        return _error(400, "Describe the music (its style, instruments, mood, tempo) in at most 1,000 characters.")
    if len(lyrics) > MAX_LYRICS:
        return _error(400, f"The lyrics are longer than {MAX_LYRICS:,} characters.")
    seconds = min(MAX_SECONDS, max(5.0, float(body.get("seconds") or 30)))
    steps = min(100, max(20, int(body.get("steps") or 60)))
    seed = int(body["seed"]) if body.get("seed") is not None else int.from_bytes(os.urandom(4), "little")

    def run(model):
        out = tempfile.mkdtemp()
        try:
            model(format="wav", audio_duration=seconds, prompt=prompt, lyrics=lyrics, infer_step=steps, manual_seeds=[seed], save_path=os.path.join(out, "music.wav"))
            files = [os.path.join(out, f) for f in os.listdir(out) if f.endswith(".wav")]
            if not files:
                raise Refused(500, "The music model made nothing.")
            return sf.read(files[0], dtype="float32", always_2d=False)
        finally:
            for f in os.listdir(out):
                os.remove(os.path.join(out, f))
            os.rmdir(out)

    wave, rate = await run_in_threadpool(_work, "music", run)
    return Response(_mp3(wave, rate), media_type="audio/mpeg", headers={"X-Seconds": f"{len(wave) / rate:.2f}", "X-Seed": str(seed)})


@app.exception_handler(Exception)
async def failed(_: Request, e: Exception):
    traceback.print_exc()
    if isinstance(e, torch.OutOfMemoryError):
        with _lock:
            for kind in list(_loaded):
                _unload(kind)
        return _error(503, "The GPU ran out of memory for this. Try again when the chat models have made room.")
    return _error(500, f"{type(e).__name__}: {e}")
