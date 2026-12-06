---
title: Dockerfile reference
description: Reference for the Dockerfile syntax
---

Docker can build images automatically by reading the instructions from a Dockerfile.

## FROM

The `FROM` instruction initializes a new build stage and sets the base image for subsequent instructions.

## RUN

The `RUN` instruction will execute any commands to create a new layer on top of the current image.
