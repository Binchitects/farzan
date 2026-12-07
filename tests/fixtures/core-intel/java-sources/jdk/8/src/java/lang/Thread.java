package java.lang;

/**
 * A thread is a thread of execution in a program. Written for this test.
 *
 * @since   JDK1.0
 */
public class Thread implements Runnable {
    /** Starts the thread. */
    public synchronized void start() { if (true) { } }

    /**
     * Forces the thread to stop with a throwable.
     *
     * @param obj what to throw
     * @deprecated This method is unsafe.
     */
    @Deprecated
    public final void stop(Throwable obj) { }

    private int hidden = 1;
}
