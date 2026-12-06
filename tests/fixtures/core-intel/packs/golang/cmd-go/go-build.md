# go build: Compile packages and dependencies

Usage:

```go
go build [-o output] [build flags] [packages]
```

Build compiles the packages named by the import paths,
along with their dependencies, but it does not install the results.
