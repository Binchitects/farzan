package com.sun.tools.javac.code;

public enum Source {
    JDK21("21");

    public enum Feature {
        LOCAL_VARIABLE_TYPE_INFERENCE(JDK10),
        UNDERSCORE_IDENTIFIER(MIN, JDK8),
        RECORDS(JDK16, Fragments.FeatureRecords, DiagKind.PLURAL),
        PRIMITIVE_PATTERNS(JDK21),
        ;
    }
}
