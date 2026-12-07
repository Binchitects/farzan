# java.util.stream.Stream

interface in package `java.util.stream`, module `java.base`.
Java: since 8 · in 8, 21.

```java
public interface Stream<T> extends BaseStream<T, Stream<T>>
```

A sequence of elements supporting aggregate operations, documented in Markdown. Written for this test.

## Stream.map(Function) — since Java 8

Java: since 8 · in 8, 21.

```java
<R> Stream<R> map(Function<? super T, ? extends R> mapper)
```

Returns a stream of the results of applying the function.

## Stream.toList() — since Java 16

Java: since 16 · in 21.

```java
default List<T> toList()
```

Accumulates the elements of this stream into a `List`.

Returns: a List containing the stream elements

## Other members of Stream

- `int[] SIZES`
