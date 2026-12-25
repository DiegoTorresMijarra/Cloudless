package app.devicecloud.engine.protocol

import app.devicecloud.engine.platform.StopSignal
import app.devicecloud.engine.platform.onStop
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import okhttp3.Call
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody

/** The signal that cancels the protocol calls made on this thread. */
private val interruption = ThreadLocal<StopSignal?>()

/** Every protocol call [block] makes on this thread is cancelled when [stop] is raised. [block] must not suspend. */
internal fun <T> interruptibleBy(stop: StopSignal, block: () -> T): T {
    val before = interruption.get()
    interruption.set(stop)
    return try {
        block()
    } finally {
        interruption.set(before)
    }
}

/** The answer with its body already read, so that the stop also covers a body that does not arrive. */
internal fun Call.executeInterruptibly(): Response {
    val stop = interruption.get() ?: return execute()
    return stop.onStop { cancel() }.use {
        val answer = execute()
        answer.newBuilder().body(answer.body.bytes().toResponseBody(answer.body.contentType())).build()
    }
}

/** A wait that ends as soon as the stop is raised. */
internal suspend fun StopSignal.interrupting(block: suspend () -> Unit) = coroutineScope {
    val waiting = launch { block() }
    val watcher = launch {
        requested().first { it != null }
        waiting.cancel()
    }
    waiting.join()
    watcher.cancelAndJoin()
}
