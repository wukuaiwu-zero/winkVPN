package com.winkvpn.android

import org.junit.Assert.assertEquals
import org.junit.Test

class AppThemeTest {
    @Test fun savedThemeIdsRoundTrip() {
        for (theme in AppTheme.values()) {
            assertEquals(theme, AppTheme.fromId(theme.id))
        }
        assertEquals(AppTheme.GLASS, AppTheme.fromId("glass"))
        assertEquals(AppTheme.QUANTUM, AppTheme.fromId("unknown"))
    }
}
