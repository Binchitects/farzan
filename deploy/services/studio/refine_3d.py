# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
A 3D model's shape made finer from the picture it was made of (DetailGen3D): the shape is read into the numbers its
decoder draws shapes from, those are moved toward a detailed shape's as the picture says, and drawn again. It keeps the
model's place, size and colours.

The shape's encoder and decoder are TripoSG's, whose code is in the image (three_d.py). The network that does the moving
is written here: a transformer whose blocks are steered by the step they are at.
"""
from __future__ import annotations

import io
import os

import numpy as np
import torch
import torch.nn.functional as F
from torch import nn

# How many points of the surface the encoder reads, and how many of its numbers (tokens) a shape becomes.
POINTS = 20_480
# The longest side it is set to, and the box the shape is looked for in.
SIDE, BOX = 1.9, 1.005
# The box is first looked at in this many cells a side, then the cells the surface is in, each side in FINER parts.
COARSE, FINER = 128, 4
# How far from the first shape, on average, one still is that shape made finer (its longest side is SIDE). Measured: 0.011 to
# 0.013, whatever the picture shows; a ball in a robot's place is 0.27.
FAR = 0.05


class _Attention(nn.Module):
    def __init__(self, width: int, heads: int, context: int):
        super().__init__()
        self.heads = heads
        self.to_q = nn.Linear(width, width, bias=False)
        self.to_k = nn.Linear(context, width, bias=False)
        self.to_v = nn.Linear(context, width, bias=False)
        self.to_out = nn.ModuleList([nn.Linear(width, width)])

    def forward(self, x, context):
        def heads(*parts):
            # The weights were taught with these side by side, then dealt out to the heads: each head's share holds its own
            # part of every one. (Split one by one instead, every weight still has a place, and what comes out is wrong.)
            return [p.transpose(1, 2) for p in torch.cat(parts, dim=-1).unflatten(-1, (self.heads, -1)).chunk(len(parts), dim=-1)]

        if context is x:
            q, k, v = heads(self.to_q(x), self.to_k(x), self.to_v(x))
        else:
            (q,), (k, v) = heads(self.to_q(x)), heads(self.to_k(context), self.to_v(context))
        return self.to_out[0](F.scaled_dot_product_attention(q, k, v).transpose(1, 2).flatten(2))


class _Gelu(nn.Module):
    def __init__(self, width: int, inner: int):
        super().__init__()
        self.proj = nn.Linear(width, inner)

    def forward(self, x):
        return F.gelu(self.proj(x))


class _Feed(nn.Module):
    def __init__(self, width: int):
        super().__init__()
        self.net = nn.ModuleList([_Gelu(width, width * 4), nn.Identity(), nn.Linear(width * 4, width)])

    def forward(self, x):
        for layer in self.net:
            x = layer(x)
        return x


class _Norm(nn.LayerNorm):
    """Reckoned in 32 bits, whatever the model is in."""

    def forward(self, x):
        return F.layer_norm(x.float(), self.normalized_shape, self.weight.float(), self.bias.float(), self.eps).to(x.dtype)


class _Block(nn.Module):
    def __init__(self, width: int, heads: int, context: int):
        super().__init__()
        self.norm1, self.norm2, self.norm3 = _Norm(width), _Norm(width), _Norm(width)
        self.attn1 = _Attention(width, heads, width)
        self.attn2 = _Attention(width, heads, context)
        self.ff = _Feed(width)
        # What the step makes of each part: moved, scaled, and how much of it is taken.
        self.adaln_modulation = nn.Sequential(nn.SiLU(), nn.Linear(width, 9 * width))

    def forward(self, x, picture, step):
        a_shift, a_scale, a_gate, b_shift, b_scale, b_gate, c_shift, c_scale, c_gate = self.adaln_modulation(step).chunk(9, dim=-1)
        own = self.norm1(x) * (1 + a_scale) + a_shift
        x = x + a_gate * self.attn1(own, own)
        x = x + b_gate * self.attn2(self.norm2(x) * (1 + b_scale) + b_shift, picture)
        return x + c_gate * self.ff(self.norm3(x) * (1 + c_scale) + c_shift)


class _Step(nn.Module):
    def __init__(self, width: int):
        super().__init__()
        self.linear_1 = nn.Linear(width, width * 4)
        self.linear_2 = nn.Linear(width * 4, width)

    def forward(self, x):
        return self.linear_2(F.gelu(self.linear_1(x)))


class Mover(nn.Module):
    """The network: a shape's numbers, the picture's and the step, to the way the shape's numbers go."""

    def __init__(self, num_attention_heads=12, width=768, in_channels=64, num_layers=24, cross_attention_dim=1024):
        super().__init__()
        self.width = width
        self.time_proj = _Step(width)
        self.proj_in = nn.Linear(in_channels, width)
        self.blocks = nn.ModuleList([_Block(width, num_attention_heads, cross_attention_dim) for _ in range(num_layers)])
        self.norm_out = _Norm(width)
        self.proj_out = nn.Linear(width, in_channels)

    def forward(self, x, at: float, picture):
        half = self.width // 2
        waves = at * torch.exp(-np.log(10_000.0) * torch.arange(half, dtype=torch.float32, device=x.device) / half)
        step = self.time_proj(torch.cat([waves.sin(), waves.cos()]).to(x.dtype))[None, None]
        x = self.proj_in(x)
        for block in self.blocks:
            x = block(x, picture, step)
        return self.proj_out(self.norm_out(x))


def spread(points: torch.Tensor, count: int) -> torch.Tensor:
    """The indices of this many of the points, each the farthest from those taken before it (the first one first)."""
    points = points.float()
    taken = torch.zeros(count, dtype=torch.long, device=points.device)
    away = torch.full((len(points),), float("inf"), device=points.device)
    for i in range(1, count):
        away = torch.minimum(away, (points - points[taken[i - 1]]).square().sum(-1))
        taken[i] = away.argmax()
    return taken


class Refiner:
    def __init__(self, path: str, device: str):
        import json

        from safetensors.torch import load_file
        from transformers import BitImageProcessor, Dinov2Model
        from triposg.models.autoencoders import TripoSGVAEModel, autoencoder_kl_triposg

        self.device = device
        self.dtype = torch.float16 if device == "cuda" else torch.float32
        # The encoder picks points spread over the surface with a library built against CUDA, left out of the image: ours instead.
        autoencoder_kl_triposg.fps = lambda points, batch, ratio, random_start: spread(points, round(len(points) * ratio))
        # Each part is made by what it is here, not by the code a settings file names, and every weight has to find its place:
        # one left as it was made would still give a shape, a wrong one.
        with open(os.path.join(path, "transformer", "config.json")) as f:
            cfg = {k: v for k, v in json.load(f).items() if not k.startswith("_")}
        self.mover = Mover(**cfg)
        self.mover.load_state_dict(load_file(os.path.join(path, "transformer", "diffusion_pytorch_model.safetensors")), strict=True)
        self.mover.to(device, self.dtype).eval()
        self.shapes = self._whole(TripoSGVAEModel, path, "vae")
        self.eyes = self._whole(Dinov2Model, path, "image_encoder_1")
        self.look = BitImageProcessor.from_pretrained(os.path.join(path, "feature_extractor_1"), local_files_only=True)

    def _whole(self, kind, path: str, part: str):
        model, info = kind.from_pretrained(os.path.join(path, part), local_files_only=True, output_loading_info=True)
        if wrong := [*info["missing_keys"], *info["unexpected_keys"], *info["mismatched_keys"]]:
            raise ValueError(f"The refiner's {part} is not the one this reads: {wrong[0]} has no place.")
        return model.to(self.device, self.dtype).eval()

    def read(self, mesh, seed: int) -> torch.Tensor:
        """A mesh (set in the box) as the numbers its decoder draws it from."""
        import trimesh

        points, faces = trimesh.sample.sample_surface(mesh, POINTS, seed=seed)
        surface = np.concatenate([points, mesh.face_normals[faces]], axis=-1)
        found = self.shapes.encode(torch.from_numpy(surface).to(self.device, self.dtype)[None], seed=seed).latent_dist
        return found.mode()

    def move(self, shape: torch.Tensor, picture, steps: int, strength: float) -> torch.Tensor:
        """Those numbers moved, step by step, toward the shape the picture shows in detail."""
        seen = self.eyes(self.look(picture, return_tensors="pt").pixel_values.to(self.device, self.dtype)).last_hidden_state
        both = torch.cat([torch.zeros_like(seen), seen])
        shape = shape.float()
        for i in range(steps):
            blind, looking = self.mover(shape.to(self.dtype).expand(2, -1, -1), 1000.0 * (1 - i / steps), both).float().chunk(2)
            shape = shape + (blind + strength * (looking - blind)) / steps
        return shape.to(self.dtype)

    def draw(self, shape: torch.Tensor, near: np.ndarray, coarse: int = COARSE, finer: int = FINER):
        """
        The mesh of the numbers. The whole box is looked at in coarse cells, then only the cells the surface goes through (and
        those the first model's did, `near`: a wall thinner than a cell shows in no corner of it), each in finer parts.
        """
        import trimesh
        from scipy.ndimage import binary_dilation
        from skimage import measure

        def ask(points: np.ndarray) -> np.ndarray:
            out = self.shapes._decode(shape, torch.from_numpy(points.astype(np.float32))[None], num_chunks=100_000, to_cpu=True, return_dict=False)
            return (out[0] if isinstance(out, tuple) else out).float().numpy().reshape(-1)

        line = np.linspace(-BOX, BOX, coarse + 1, dtype=np.float32)
        whole = ask(np.stack(np.meshgrid(line, line, line, indexing="ij"), -1).reshape(-1, 3)).reshape((coarse + 1,) * 3)
        inside = whole > 0
        corners = sum(inside[a:coarse + a, b:coarse + b, c:coarse + c].astype(np.int8) for a in (0, 1) for b in (0, 1) for c in (0, 1))
        cells = (corners > 0) & (corners < 8)
        at = np.clip(((near + BOX) / (2 * BOX) * coarse).astype(int), 0, coarse - 1)
        cells[tuple(at.T)] = True
        cells = binary_dilation(cells, np.ones((3, 3, 3), bool))
        side = coarse * finer + 1
        # Everywhere else the coarse look's own values, between its points: far from the surface, only their sign is read.
        field = F.interpolate(torch.from_numpy(whole)[None, None], size=(side,) * 3, mode="trilinear", align_corners=True)[0, 0].numpy()
        wanted = np.zeros((side,) * 3, bool)
        fine = cells.repeat(finer, 0).repeat(finer, 1).repeat(finer, 2)
        for a in (0, 1):
            for b in (0, 1):
                for c in (0, 1):
                    wanted[a:side - 1 + a, b:side - 1 + b, c:side - 1 + c] |= fine
        where = np.argwhere(wanted)
        field[tuple(where.T)] = ask(where * (2 * BOX / (side - 1)) - BOX)
        if field.min() >= 0 or field.max() <= 0:
            raise ValueError("No shape came out of this model and picture.")
        points, faces, _, _ = measure.marching_cubes(field, 0, method="lewiner")
        return trimesh.Trimesh((points * (2 * BOX / (side - 1)) - BOX).astype(np.float32), np.ascontiguousarray(faces), process=False)


def opened(glb: bytes):
    """The one mesh of a GLB, its parts put together where the file places them."""
    import trimesh

    try:
        mesh = trimesh.load(io.BytesIO(glb), file_type="glb", force="mesh")
    except Exception as e:
        raise ValueError("This is not a 3D model this reads (GLB).") from e
    if not len(getattr(mesh, "faces", ())) or not max(mesh.extents) > 0:
        raise ValueError("This 3D model has no surface to refine.")
    return mesh


def boxed(mesh):
    """A copy set in the box the models were taught in, and what puts it back: its centre and scale."""
    centre, scale = mesh.bounds.mean(axis=0), SIDE / float(max(mesh.extents))
    out = mesh.copy()
    out.apply_translation(-centre)
    out.apply_scale(scale)
    return out, centre, scale


def refine(model: Refiner, glb: bytes, picture, faces: int, seed: int, steps: int = 50, strength: float = 10.0) -> tuple[bytes, int]:
    """The GLB with its shape made finer as an RGBA picture of it shows, its faces at most this many, and how many it has."""
    from scipy.spatial import cKDTree

    from three_d import _without_specks, cut_to_object, finished

    first = opened(glb)
    colours = None
    if first.visual.defined:
        # A texture's colours too, read at its points.
        colours = np.asarray((first.visual if first.visual.kind == "vertex" else first.visual.to_color()).vertex_colors)
        colours = colours if len(colours) == len(first.vertices) else None
    small, centre, scale = boxed(first)
    np.random.seed(seed)
    near = np.asarray(small.sample(200_000))
    shape = model.move(model.read(small, seed), cut_to_object(picture, 255, 0.83), steps, strength)
    mesh = _without_specks(model.draw(shape, near))
    # Not this shape any more: something went wrong (a picture of another thing does not do this, it only gives its style).
    if cKDTree(near).query(mesh.vertices[:: max(1, len(mesh.vertices) // 20_000)])[0].mean() > FAR:
        raise ValueError("What came out is another shape, so it is not kept. Try another picture of this model, seen whole from its front.")
    mesh.apply_scale(1 / scale)
    mesh.apply_translation(centre)
    mesh = finished(mesh, faces, None if colours is None else (first.vertices, colours))
    out = io.BytesIO()
    mesh.export(out, file_type="glb")
    return out.getvalue(), len(mesh.faces)
