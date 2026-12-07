package java.lang;

/**
 * This is the common base class of all record classes. Written for this test.
 *
 * @since 16
 */
public abstract class Record {
    /** Constructor for record classes to call. */
    protected Record() {}

    /**
     * Indicates whether some other object is {@linkplain Object#equals(Object) equal to {@code this}}.
     *
     * @param   obj   the reference object with which to compare.
     * @return  {@code true} if this record is equal to the argument.
     */
    @Override
    public abstract boolean equals(Object obj);
}
