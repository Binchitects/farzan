package java.util.stream;

/// A sequence of elements supporting aggregate operations, documented in Markdown. Written for this test.
///
/// @since 1.8
public interface Stream<T> extends BaseStream<T, Stream<T>> {
    /**
     * Accumulates the elements of this stream into a {@code List}.
     *
     * @return a List containing the stream elements
     * @since 16
     */
    @SuppressWarnings("unchecked")
    default List<T> toList() {
        return (List<T>) Collections.unmodifiableList(new ArrayList<>(Arrays.asList(this.toArray())));
    }

    /** Returns a stream of the results of applying the function. */
    <R> Stream<R> map(Function<? super T, ? extends R> mapper);

    int[] SIZES = {1, 2};
}
