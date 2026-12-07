package com.sun.tools.javac.code;

public class Preview {
    public boolean isPreview(Feature feature) {
        return switch (feature) {
            case PRIMITIVE_PATTERNS -> true;
            default -> false;
        };
    }
}
