// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
/**
 * The code-intelligence service's name people see, set at build time (the repository's branding.env, or CORE_INTEL_NAME
 * in the build's environment): vite.config.ts gives it as VITE_CORE_INTEL_NAME. Text uses it, never a name spelled out.
 */
export const coreIntelName: string = import.meta.env.VITE_CORE_INTEL_NAME || "Core Intel";
