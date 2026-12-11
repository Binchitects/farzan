# libFuzzer: a library for coverage-guided fuzz testing (libFuzzer 21.1.0, security testing)

## Fuzz Target

To fuzz a parser, implement a `fuzz target` that feeds it the bytes:

```c++
extern "C" int LLVMFuzzerTestOneInput(const uint8_t *Data, size_t Size) {
  Parse(Data, Size);
  return 0;
}
```

---

Source: libFuzzer 21.1.0, https://llvm.org/docs/LibFuzzer.html (Apache-2.0 WITH LLVM-exception).
