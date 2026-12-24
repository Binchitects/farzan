# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# The media studio's own models (server.py): on the GPU BiRefNet lite, Chatterbox, ACE-Step; on the CPU CLIPSeg.
# PyTorch from PyPI (its Linux wheels bring CUDA 13); the models' own pins (older torch and
# transformers) are not taken: they run on these. The weights are not in the image: the app
# fetches them into the model library (MODELS_DIR/studio), and this reads them from there.
FROM python:3.13-slim
# Whose image this is, and under which licences (LICENSING.md; tools/licence-check.py keeps it).
LABEL org.opencontainers.image.licenses="AGPL-3.0-only OR LicenseRef-Farzan-Commercial" \
      org.opencontainers.image.vendor="Binchitects" \
      org.opencontainers.image.source="https://github.com/Binchitects/farzan"
# The base's own packages brought up to date first: a fix Debian has shipped is in the image even when the base
# image on the registry is older than it.
RUN apt-get update && apt-get upgrade -y && rm -rf /var/lib/apt/lists/*
# PyPI over a slow or lossy link: a minute per read and ten tries before a package counts as missing (a read
# that timed out read as "no matching distribution"). Only pip reads it.
ENV PIP_DEFAULT_TIMEOUT=60 PIP_RETRIES=10

RUN pip install --no-cache-dir torch==2.11.0 torchaudio==2.11.0 torchvision==0.26.0

# ACE-Step reads lyrics' languages with py3langid's 0.3 API.
RUN pip install --no-cache-dir \
      transformers==5.17.0 tokenizers==0.23.3 huggingface_hub==1.33.0 safetensors==0.8.0 sentencepiece==0.2.3 protobuf==6.33.6 \
      numpy==2.2.6 pillow==13.0.0 einops==0.8.2 fastapi==0.136.3 uvicorn==0.54.0 \
      timm==1.0.31 kornia==0.8.3 scipy==1.18.1 librosa==1.0.1 soundfile==0.14.0 omegaconf==2.4.0 diffusers==0.41.0 \
      accelerate==1.15.0 conformer==0.3.2 s3tokenizer==0.3.0 resemble-perth==1.0.1 pyloudnorm==0.2.0 loguru==0.7.3 \
      pypinyin==0.55.0 py3langid==0.3.0 hangul-romanize==0.1.0 num2words==0.5.14 peft==0.21.2 spacy==3.8.18 \
 && pip install --no-cache-dir --no-deps chatterbox-tts==0.1.7 \
      https://github.com/ace-step/ACE-Step/archive/1bee4c9f5b43e30995f8d4d33b3919197ce1bd68.tar.gz

# 3D from a picture (three_d.py): TripoSR and TripoSG's own code (MIT), pinned, with what it reads; marching cubes
# by scikit-image (torchmcubes.py) in place of torchmcubes and diso, which are built from source against CUDA.
ARG TRIPOSR_VERSION=107cefdc244c39106fa830359024f6a2f1c78871
ARG TRIPOSG_VERSION=fc5c40990181e2a756c4e0b1c2f4d6b5202faf8c
RUN pip install --no-cache-dir trimesh==5.2.5 scikit-image==0.26.0 fast-simplification==0.2.0 jaxtyping==0.3.11 typeguard==4.7.0 \
      opencv-python-headless==5.1.0.95 imageio==2.38.2 tifffile==2026.11.26 wadler-lindig==0.1.8 \
 && python - <<'PY'
import io, os, sysconfig, tarfile, urllib.request

into = sysconfig.get_paths()["purelib"]
for repo, commit, package in (
    ("TripoSR", os.environ["TRIPOSR_VERSION"], "tsr"),
    ("TripoSG", os.environ["TRIPOSG_VERSION"], "triposg"),
):
    with urllib.request.urlopen(f"https://github.com/VAST-AI-Research/{repo}/archive/{commit}.tar.gz", timeout=600) as sent:
        archive = tarfile.open(fileobj=io.BytesIO(sent.read()), mode="r:gz")
    root = f"{repo}-{commit}/"
    for member in archive.getmembers():
        if member.isfile() and member.name.startswith(root + package + "/"):
            member.name = member.name[len(root):]
            archive.extract(member, into, filter="data")
        elif member.name == root + "LICENSE":
            member.name = f"{package}.LICENSE"
            archive.extract(member, into, filter="data")

def without(path, *lines):
    text = open(path).read()
    for line in lines:
        assert text.count(line) == 1, (path, line)
        text = text.replace(line, "")
    open(path, "w").write(text)

without(f"{into}/triposg/inference_utils.py", "from diso import DiffDMC\n")
# Its background remover and video writer, not used here (BiRefNet cuts the picture out).
without(f"{into}/tsr/utils.py", "import imageio\n", "import rembg\n")
PY

COPY torchmcubes.py three_d.py refine_3d.py pixels.py server.py /app/

ENV STUDIO_DIR=/models/studio \
    HF_HUB_OFFLINE=1 \
    TRANSFORMERS_OFFLINE=1 \
    HF_HUB_DISABLE_TELEMETRY=1 \
    HOME=/tmp \
    NUMBA_CACHE_DIR=/tmp/numba \
    MPLCONFIGDIR=/tmp/matplotlib \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1

WORKDIR /app
# pip out of the image: nothing here installs at run time, and pip carries its own copies of urllib3, msgpack and
# setuptools (with known vulnerabilities in the ones it bundles); Python's ensurepip wheel with it.
RUN python3 -m pip uninstall -y pip \
 && rm -rf /usr/local/lib/python3.13/ensurepip/_bundled /usr/local/bin/pip /usr/local/bin/pip3 /usr/local/bin/pip3.13

USER 65534:65534
EXPOSE 8000
HEALTHCHECK --interval=30s --timeout=5s --start-period=120s \
  CMD ["python3", "-c", "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8000/health', timeout=4)"]
CMD ["python3", "-m", "uvicorn", "server:app", "--host", "0.0.0.0", "--port", "8000", "--no-access-log"]
