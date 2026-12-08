# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
A vLLM general plugin (entry point arena_gguf_rope in vllm.general_plugins, which vLLM loads in each of its processes) for
GGUF files. llama.cpp's converter reorders a llama model's query and key weights for its own rotary layout (GPT-J's,
each pair side by side), so its GGUF files hold them that way. vLLM's llama model used to turn its rotary to that layout
for such a file; 0.31's does not (GGUF moved out of its tree), and vllm-gguf-plugin 0.0.5 does not either. Without this a
llama GGUF answers, wrongly: the positions are scrambled (on SmolLM2, "One, two, three, four," goes on with " and", not
" five" as on llama.cpp). With it, a llama model read from a GGUF file takes GPT-J's layout, as on llama.cpp; nothing else
changes (a snapshot, or a GGUF file of another architecture: Qwen's are not reordered).

Since vLLM's nightly 899943466f2d, a llama model resolves to vLLM's Transformers backend, which has no rotary of vLLM's to
turn and reads a GGUF file with tied embeddings wrongly (its output head is the embedding, with no bias). In a server of a
GGUF file (ARENA_GGUF, set by serve.py) a llama model is vLLM's own llama class again, and the backend's logits (for the
other families on it, qwen2 among them) take a head without a bias. A server of a snapshot is left as vLLM has it.

The images install it (services/vllm.Dockerfile, services/vllm-pypi.Dockerfile) beside vLLM, with its entry point; a change
here takes a new image (compose mounts services/vllm/, not this file).
"""
from __future__ import annotations

import os


def native_for_gguf() -> None:
    """In a GGUF file's server: llama as vLLM's own class, and the Transformers backend's logits from a tied head."""
    from vllm.model_executor.models import ModelRegistry
    from vllm.model_executor.models.transformers import causal

    ModelRegistry.register_model("LlamaForCausalLM", "vllm.model_executor.models.llama:LlamaForCausalLM")
    backend = causal.CausalMixin
    if getattr(backend, "_arena_tied_head", False):
        return
    own = backend.compute_logits

    def compute_logits(self, hidden_states):
        if getattr(self, "opaque_head", None) is None and not hasattr(self.lm_head, "bias"):
            return self.logits_processor(self.lm_head, hidden_states, None)
        return own(self, hidden_states)

    backend.compute_logits = compute_logits
    backend._arena_tied_head = True


def register() -> None:
    if os.environ.get("ARENA_GGUF") == "1":
        native_for_gguf()
    from vllm.model_executor.layers.rotary_embedding import get_rope
    from vllm.model_executor.models import llama

    attention = llama.LlamaAttention
    if getattr(attention, "_arena_gguf_rope", False):
        return
    own = attention._init_rotary_emb

    def _init_rotary_emb(self, config, quant_config=None):
        own(self, config, quant_config=quant_config)
        if quant_config is not None and quant_config.get_name() == "gguf" and getattr(config, "model_type", None) == "llama":
            self.rotary_emb = get_rope(self.head_dim, max_position=self.max_position_embeddings,
                                       rope_parameters=getattr(config, "rope_parameters", None), is_neox_style=False)

    attention._init_rotary_emb = _init_rotary_emb
    attention._arena_gguf_rope = True
