# java.lang.Thread

class in package `java.lang`, module `java.base`.
Java: since 1.0 · in 8, 21.

```java
public class Thread implements Runnable
```

A *thread* is a thread of execution in a program. Written for this test.

## Virtual threads

 A virtual thread is scheduled by the Java runtime, not by the operating system:

```
Thread.ofVirtual().start(() -> { });
```

## Thread.start()

Java: since 8 or earlier · in 8, 21. No @since of its own; Thread is since Java 1.0.

```java
public void start()
```

Starts the thread.

## Thread.ofVirtual() — since Java 21

Java: since 21 · in 21.

```java
public static Builder.OfVirtual ofVirtual()
```

Returns a builder for creating a virtual `Thread`.

## Members of Thread removed in later releases

- `stop(Throwable)`: gone by Java 21 (last in 8). `public final void stop(Throwable obj)`
