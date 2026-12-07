API reference
=============

Raising checks
--------------

Use the helper to assert that code raises::

    with pytest.raises(ValueError):
        int("x")

.. autofunction:: pytest.raises

.. literalinclude:: example/sample.py
   :language: python
