package java.util.stream;

/**
 * A sequence of elements. Written for this test.
 *
 * @since 1.8
 */
public interface Stream<T> extends BaseStream<T, Stream<T>> {
    /** Returns a stream of the results of applying the function. */
    <R> Stream<R> map(Function<? super T, ? extends R> mapper);
}
