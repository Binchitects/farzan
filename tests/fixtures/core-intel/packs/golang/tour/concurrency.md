# A Tour of Go: Concurrency

Go provides concurrency primitives.

## Goroutines

A goroutine is a lightweight thread managed by the Go runtime.


Goroutines run in the same address space, so access to shared memory must be synchronized. The sync package provides useful primitives, although you won't need them much in Go as there are other primitives such as channels.
