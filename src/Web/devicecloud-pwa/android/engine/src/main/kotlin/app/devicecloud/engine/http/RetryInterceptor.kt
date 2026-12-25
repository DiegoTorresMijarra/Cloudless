package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import java.io.IOException
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeParseException
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLPeerUnverifiedException
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import kotlin.time.toKotlinDuration
import okhttp3.Interceptor
import okhttp3.Response

private val MAX_WAIT = 5.minutes

// "Retry-After: 0" or a date in the past would turn the loops that wait for a busy server into busy loops.
private val LEAST_WAIT = 1.seconds

internal fun Response.retryAfter(clock: ChannelClock): Duration? {
    val header = header("Retry-After")?.trim() ?: return null
    val wait = header.toLongOrNull()?.seconds
        ?: try {
            val date = ZonedDateTime.parse(header, DateTimeFormatter.RFC_1123_DATE_TIME).toInstant()
            java.time.Duration.between(clock.now(), date).toKotlinDuration()
        } catch (e: DateTimeParseException) {
            return null
        }
    return maxOf(wait, LEAST_WAIT)
}

/**
 * Retries network errors, `429` and `503`, only for the closed list of [Route.isRetryable]. It never waits more than five minutes:
 * an answer asking for more goes to the caller, which schedules it.
 */
/** A request that whoever sends it repeats later by itself: the channel does not. */
internal object SingleAttempt

internal class RetryInterceptor(
    private val state: ChannelState,
    private val clock: ChannelClock,
    private val random: () -> Double,
) : Interceptor {
    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        val single = request.tag(SingleAttempt::class.java) != null
        if (single || state.route(request)?.isRetryable != true || request.body?.isOneShot() == true) return chain.proceed(request)

        val sessionFailed = SessionFailed()
        val attempted = request.newBuilder().tag(SessionFailed::class.java, sessionFailed).build()
        var attempt = 1
        while (true) {
            var retryAfter: Duration? = null
            try {
                val response = chain.proceed(attempted)
                if (attempt == MAX_ATTEMPTS || (response.code != 429 && response.code != 503)) return response
                retryAfter = response.retryAfter(clock)
                if (retryAfter != null && retryAfter > MAX_WAIT) return response
                response.close()
            } catch (e: IOException) {
                if (attempt == MAX_ATTEMPTS || chain.isCanceled() || sessionFailed.get() || !isNetworkError(e)) throw e
            }
            clock.sleep(retryAfter ?: backoff(attempt), chain::isCanceled)
            attempt++
        }
    }

    // A certificate that is not accepted is not going to be accepted on the next attempt.
    private fun isNetworkError(e: IOException) =
        e !is ProtocolException && e !is SSLHandshakeException && e !is SSLPeerUnverifiedException

    private fun backoff(attempt: Int): Duration {
        val jitter = 1 + JITTER * (2 * random() - 1)
        return minOf((FIRST_WAIT_MILLIS * (1L shl (attempt - 1)) * jitter).toLong().milliseconds, MAX_WAIT)
    }

    private companion object {
        const val MAX_ATTEMPTS = 10
        const val JITTER = 0.2
        const val FIRST_WAIT_MILLIS = 2_000L
    }
}
