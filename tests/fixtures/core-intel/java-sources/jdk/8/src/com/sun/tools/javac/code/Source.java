package com.sun.tools.javac.code;

public enum Source {
    JDK1_8("1.8");

    public enum Feature {
        LAMBDA(JDK8),
        STRING_TEMPLATES(JDK21),
        ;
    }
}
