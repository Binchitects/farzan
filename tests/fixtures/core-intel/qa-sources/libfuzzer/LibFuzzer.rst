=======================================================
libFuzzer - a library for coverage-guided fuzz testing.
=======================================================

.. contents::
   :local:

Fuzz Target
-----------

To fuzz a parser, implement a fuzz target that feeds it the bytes:

.. code-block:: c++

  extern "C" int LLVMFuzzerTestOneInput(const uint8_t *Data, size_t Size) {
    Parse(Data, Size);
    return 0;
  }
