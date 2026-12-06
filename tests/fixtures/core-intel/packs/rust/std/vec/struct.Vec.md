# Struct std::vec::Vec

Stable since Rust 1.0.0.

```
pub struct Vec<T>
```

A contiguous growable array type, written as `Vec<T>`, short for ‘vector’.

## Examples

```
let mut v = Vec::new(); v.push(1);
```

#### pub fn push(&mut self, value: T)

Appends an element to the back of a collection.
