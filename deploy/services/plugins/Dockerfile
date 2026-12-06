# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
# The plugin runtime: plugins' server code, each plugin a worker of its own (supervisor.mjs says how it is kept apart).
# Node only, no packages: nothing to download but the base image, which the offline bundle carries.
FROM node:26.14.0-trixie-slim
# Whose image this is, and under which licences (LICENSING.md; tools/licence-check.py keeps it).
LABEL org.opencontainers.image.licenses="AGPL-3.0-only OR LicenseRef-Farzan-Commercial" \
      org.opencontainers.image.vendor="Binchitects" \
      org.opencontainers.image.source="https://github.com/Binchitects/farzan"
# Node alone: npm, npx, corepack and yarn (and the packages npm carries, with their own vulnerabilities) are not needed to
# run a plugin, and are not there for its code to reach.
RUN rm -rf /usr/local/lib/node_modules /usr/local/bin/npm /usr/local/bin/npx /usr/local/bin/corepack /opt/yarn-* \
      /usr/local/bin/yarn /usr/local/bin/yarnpkg \
 && node -e "process.exit(0)"
COPY supervisor.mjs /opt/plugins/supervisor.mjs
# Root, to give each worker its own uid; compose takes every capability but those away, and the network.
USER root
ENTRYPOINT ["node", "/opt/plugins/supervisor.mjs"]
