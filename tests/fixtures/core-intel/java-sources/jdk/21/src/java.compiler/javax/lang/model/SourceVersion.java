package javax.lang.model;

/**
 * Source versions of the Java programming language. Written for this test.
 *
 * @since 1.6
 */
public enum SourceVersion {
    /**
     * Additions in this release include lambda expressions and default methods.
     * @since 1.8
     * @see <a href="https://jcp.org/en/jsr/detail?id=335">
     * JSR 335: Lambda Expressions</a>
     */
    RELEASE_8,

    /**
     * The version introduced by the Java Platform, Standard Edition
     * 10.
     *
     * Additions in this release include local-variable type inference
     * ({@code var}).
     *
     * @since 10
     * @see <a href="https://openjdk.org/jeps/286">
     * JEP 286: Local-Variable Type Inference</a>
     */
    RELEASE_10,
    ;
}
