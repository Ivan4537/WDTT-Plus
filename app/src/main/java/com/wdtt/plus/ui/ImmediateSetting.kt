package com.wdtt.plus.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import com.wdtt.plus.SavedUiSetting
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

@Stable
internal class ImmediateSetting<T>(initial: SavedUiSetting<T>) {
    var value by mutableStateOf(initial.value)
        private set
    private var observed = initial
    private var committed = initial
    private var request = 0L
    private var pending: Long? = null
    private var acknowledged: SavedUiSetting<T>? = null
    private var lastWriteFailed = false
    private val writes = Mutex()

    fun observe(saved: SavedUiSetting<T>) {
        observed = saved
        if (saved.revision >= committed.revision) committed = saved
        if (pending == null || acknowledged?.let { saved.revision >= it.revision } == true) {
            pending = null
            acknowledged = null
            value = saved.value
        }
    }

    fun change(next: T, scope: CoroutineScope, save: suspend (T) -> SavedUiSetting<T>, onFailure: () -> Unit) {
        val id = ++request
        pending = id
        lastWriteFailed = false
        acknowledged = null
        value = next
        // Acquire in click order before dispatching storage work. Never cancel
        // an earlier write after it might already have committed to DataStore.
        scope.launch(start = CoroutineStart.UNDISPATCHED) {
            writes.withLock {
                try {
                    val saved = withContext(Dispatchers.IO) { save(next) }
                    if (saved.revision >= committed.revision) committed = saved
                    if (pending == id) {
                        acknowledged = saved
                        value = saved.value
                        observe(observed)
                    }
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (_: Exception) {
                    if (pending == id) {
                        lastWriteFailed = true
                        acknowledged = committed
                        value = committed.value
                        observe(observed)
                    }
                    onFailure()
                }
            }
        }
    }

    suspend fun awaitSaved() = writes.withLock {
        check(!lastWriteFailed) { "Не удалось сохранить настройки. Повторите изменение перед подключением." }
    }
}

@Composable
internal fun <T> rememberImmediateSetting(key: Any, saved: SavedUiSetting<T>): ImmediateSetting<T> {
    val state = remember(key) { ImmediateSetting(saved) }
    SideEffect { state.observe(saved) }
    return state
}
