# podman-run - Run a command in a new container

## NAME
podman-run - Run a command in a new container

## SYNOPSIS
**podman run** [*options*] *image* [*command* [*arg* ...]]

## DESCRIPTION
Run a process in a new container. **podman run** starts a process with its own file system, its own networking, and its own isolated process tree.

## OPTIONS

The **--format** option takes a Go template such as `{{.Names}}`.

#### **--name**=*name*

Assign a name to the container. If no name is assigned, Podman generates a random name.
