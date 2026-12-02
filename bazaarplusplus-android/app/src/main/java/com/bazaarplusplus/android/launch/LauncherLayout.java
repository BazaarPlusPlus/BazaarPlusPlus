package com.bazaarplusplus.android.launch;

enum LauncherLayout {
    COLUMN, PANES, WIDE;

    static LauncherLayout of(int width, int height, boolean largeText, float paneBreakpoint, float coverPaneBreakpoint) {
        if (largeText || width < paneBreakpoint) return COLUMN;
        return width < coverPaneBreakpoint || height >= width ? PANES : WIDE;
    }
}
