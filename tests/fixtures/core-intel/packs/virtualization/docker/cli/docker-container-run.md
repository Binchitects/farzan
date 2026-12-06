# docker container run

Create and run a new container from an image

```
docker container run [OPTIONS] IMAGE [COMMAND] [ARG...]
```

Aliases: docker container run, docker run

The `docker run` command runs a command in a new container, pulling the image if needed and starting the container.

## Options

- `--detach`, `-d` bool: Run container in background and print container ID
- `--publish`, `-p` list: Publish a container's port(s) to the host

## Examples

### Assign name (--name) {#name}

The `--name` flag lets you specify a custom identifier for a container.
