# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
A 3D model from a picture: TripoSR (quick, with the picture's colours) and TripoSG (finer shape, no colours), as GLB.
Their code is in the image (Dockerfile), their weights in the model library. The object is cut from its background
first (BiRefNet, server.py) and set where each model expects it.
"""
from __future__ import annotations

import io
import os

import numpy as np
import torch
from PIL import Image

# Mesh extraction asks the shape's decoder about points this many at a time: what a GPU holds.
CHUNK = 200_000


def cut_to_object(picture: Image.Image, background: int, fill: float) -> Image.Image:
    """The object of an RGBA picture, square, filling this part of the side, on a plain background."""
    alpha = np.asarray(picture)[:, :, 3]
    rows, cols = np.where(alpha > 25)
    if not len(rows):
        raise ValueError("Nothing was found in the picture to make a model of.")
    obj = picture.crop((int(cols.min()), int(rows.min()), int(cols.max()) + 1, int(rows.max()) + 1))
    side = int(round(max(obj.size) / fill))
    square = Image.new("RGB", (side, side), (background,) * 3)
    square.paste(obj, ((side - obj.width) // 2, (side - obj.height) // 2), obj)
    return square


def load(kind: str, path: str, device: str):
    if kind == "triposr":
        from omegaconf import OmegaConf
        import tsr.models.tokenizers.image as image_tokenizer
        from tsr.system import TSR

        # Its image encoder's settings, read from the library (nothing is fetched).
        image_tokenizer.hf_hub_download = lambda repo_id, filename: os.path.join(path, "dino", filename)
        cfg = OmegaConf.load(os.path.join(path, "config.yaml"))
        OmegaConf.resolve(cfg)
        # A model's settings name the classes it is built of: only TripoSR's own, as anything else named there would run.
        if other := [v for k, v in _named(cfg) if not str(v).startswith("tsr.")]:
            raise ValueError(f"This model's config.yaml names code that is not TripoSR's ({other[0]}): it is not loaded.")
        model = TSR(cfg)
        state = torch.load(os.path.join(path, "model.ckpt"), map_location="cpu", weights_only=True)
        model.load_state_dict(_renamed(state, model.state_dict()))
        model.renderer.set_chunk_size(8192)
        return model.to(device).eval()
    from triposg.pipelines.pipeline_triposg import TripoSGPipeline

    return TripoSGPipeline.from_pretrained(path, local_files_only=True).to(device, torch.float16)


def _named(cfg):
    """Every class a settings file names (its keys ending in _cls), at any depth."""
    for key, value in cfg.items():
        if str(key).endswith("_cls"):
            yield key, value
        elif hasattr(value, "items"):
            yield from _named(value)


# The image encoder's weights are saved under the names Transformers 4 gave them; Transformers 5 names them these.
_VIT_NAMES = (
    (".encoder.layer.", ".layers."), (".attention.attention.query.", ".attention.q_proj."), (".attention.attention.key.", ".attention.k_proj."),
    (".attention.attention.value.", ".attention.v_proj."), (".attention.output.dense.", ".attention.o_proj."), (".intermediate.dense.", ".mlp.fc1."),
    (".output.dense.", ".mlp.fc2."),
)


def _renamed(state: dict, wanted: dict) -> dict:
    out = {}
    for name, value in state.items():
        if name not in wanted and name.startswith("image_tokenizer.model."):
            for old, new in _VIT_NAMES:
                name = name.replace(old, new)
        out[name] = value
    return out


def _without_specks(mesh):
    """The mesh without the stray pieces a field leaves about an object: those under a hundredth of its faces."""
    import trimesh

    pieces = mesh.split(only_watertight=False)
    if len(pieces) < 2:
        return mesh
    least = len(mesh.faces) / 100
    return trimesh.util.concatenate([p for p in pieces if len(p.faces) >= least] or [max(pieces, key=lambda p: len(p.faces))])


def finished(mesh, faces: int, painted=None):
    """A mesh of at most this many faces, wound to face outwards; coloured as `painted` (points and their colours) is nearest to each of its points."""
    import trimesh

    if len(mesh.faces) > faces:
        import fast_simplification

        points, triangles = fast_simplification.simplify(mesh.vertices.astype(np.float32), mesh.faces.astype(np.int64), target_count=faces)
        mesh = trimesh.Trimesh(points, triangles, process=False)
    if painted is not None:
        from scipy.spatial import cKDTree

        mesh.visual.vertex_colors = painted[1][cKDTree(painted[0]).query(mesh.vertices)[1]]
    # Marching cubes' triangles come either way round.
    trimesh.repair.fix_normals(mesh)
    if mesh.volume < 0:
        mesh.invert()
    return mesh


def make(kind: str, model, picture: Image.Image, device: str, faces: int, seed: int) -> tuple[bytes, int]:
    """The GLB of the object in an RGBA picture, its faces at most this many, and how many it has."""
    import trimesh

    if kind == "triposr":
        image = cut_to_object(picture, 127, 0.85)
        codes = model([image], device=device)
        mesh = model.extract_mesh(codes, True, resolution=256)[0]
        # Its Z is up and it faces +X: glTF's Y up, facing the viewer.
        mesh.apply_transform(trimesh.transformations.rotation_matrix(-np.pi / 2, [1, 0, 0]))
        mesh.apply_transform(trimesh.transformations.rotation_matrix(-np.pi / 2, [0, 1, 0]))
    else:
        image = cut_to_object(picture, 255, 0.83)
        vae, decode = model.vae, model.vae.decode

        def in_pieces(latents, sampled_points, **kwargs):
            parts = [decode(latents, sampled_points=p, **kwargs).sample for p in sampled_points.split(CHUNK, dim=1)]
            return type("Decoded", (), {"sample": torch.cat(parts, dim=1)})()

        vae.decode = in_pieces
        try:
            # One dense grid of 256³. Its finer second pass (to 512³) puts values in the wrong cells, which shreds the
            # surface and takes minutes; a coarse-to-fine pass of our own lost thin walls.
            found = model(image=image, generator=torch.Generator(device=device).manual_seed(seed), num_inference_steps=50, guidance_scale=7.0,
                          dense_octree_depth=8, hierarchical_octree_depth=8, use_flash_decoder=False).samples[0]
        finally:
            vae.decode = decode
        if found[0] is None:
            raise ValueError("No shape came out of this picture.")
        mesh = trimesh.Trimesh(found[0].astype(np.float32), np.ascontiguousarray(found[1]))
    if not len(mesh.faces):
        raise ValueError("No shape came out of this picture.")
    mesh = _without_specks(mesh)
    colours = mesh.visual.vertex_colors if kind == "triposr" else None
    print(kind, "shape:", len(mesh.faces), "faces, watertight", mesh.is_watertight, flush=True)
    mesh = finished(mesh, faces, None if colours is None else (mesh.vertices, colours))
    if colours is not None:
        # glTF's vertex colours are linear; the picture's are sRGB.
        linear = np.asarray(mesh.visual.vertex_colors, dtype=np.float32) / 255.0
        linear[:, :3] = np.where(linear[:, :3] <= 0.04045, linear[:, :3] / 12.92, ((linear[:, :3] + 0.055) / 1.055) ** 2.4)
        mesh.visual.vertex_colors = np.round(linear * 255).astype(np.uint8)
    out = io.BytesIO()
    mesh.export(out, file_type="glb")
    return out.getvalue(), len(mesh.faces)
