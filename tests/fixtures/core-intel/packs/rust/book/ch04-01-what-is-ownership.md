# What Is Ownership?

_Ownership_ is a set of rules that govern how a Rust program manages memory. Each value has an owner, and there can only be one owner at a time. When the owner goes out of scope, the value will be dropped.

    let s1 = String::from("hello");
    let s2 = s1;


Moving a `String` into another variable invalidates the first one.
