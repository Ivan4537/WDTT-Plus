package com.wdtt.plus.ui

/** Warn on a completed move from at most 18 workers to more than 18. No persisted suppression. */
internal class VkAccountPowerWarning {
    private var start: Float? = null

    fun change(current: Float) {
        // Keep the value before the first change, even if a drag crosses the threshold repeatedly.
        if (start == null) start = current
    }

    fun finish(selected: Float): Boolean {
        val previous = start
        start = null
        return previous != null && previous <= 18f && selected > 18f
    }
}
