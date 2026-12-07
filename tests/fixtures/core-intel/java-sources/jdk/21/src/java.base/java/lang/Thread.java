package java.lang;

/**
 * A <i>thread</i> is a thread of execution in a program. Written for this test.
 *
 * <h2 id="virtual-threads">Virtual threads</h2>
 * <p> A virtual thread is scheduled by the Java runtime, not by the operating system:
 * {@snippet lang=java :
 *     Thread.ofVirtual().start(() -> { });
 * }
 *
 * @since   1.0
 */
public class Thread implements Runnable {
    private static final String BRACE = "{ not a block";

    /** Starts the thread. */
    public void start() {
        Runnable r = () -> { System.out.println("}"); };
    }

    /**
     * {@return a builder for creating a virtual {@code Thread}}
     *
     * @since 21
     */
    public static Builder.OfVirtual ofVirtual() {
        return null;
    }

    /** A builder of threads. @since 21 */
    public sealed interface Builder {
        /** A builder of virtual threads. @since 21 */
        sealed interface OfVirtual extends Builder { }
    }

    /** The states of a thread. @since 1.5 */
    public enum State {
        /** Not yet started. */
        NEW,
        /** Running. */
        RUNNABLE;
    }

    static void packagePrivate() { }
}
