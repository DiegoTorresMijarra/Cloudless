package app.devicecloud.backup.bridge

import android.util.Log
import kotlinx.coroutines.CoroutineExceptionHandler

/**
 * For what is launched and forgotten: the state may not take a write (a full disk), and that must not close the app.
 * Whatever was not written is asked again by the next tick.
 */
internal val logged = CoroutineExceptionHandler { _, e -> Log.w("DeviceCloud", "Background work failed: ${e.javaClass.simpleName}") }
