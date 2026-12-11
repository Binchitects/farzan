# API reference (pytest 9.2.0, unit testing)

## Raising checks

Use the helper to assert that code raises:

```
with pytest.raises(ValueError):
    int("x")
```

**pytest.raises**

```
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
def test_sample():
    assert 1 + 1 == 2
```

---

Source: pytest 9.2.0, https://docs.pytest.org/en/stable/reference.html (MIT).
