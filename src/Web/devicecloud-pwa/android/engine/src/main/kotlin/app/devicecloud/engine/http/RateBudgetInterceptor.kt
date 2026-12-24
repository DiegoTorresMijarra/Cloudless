package app.devicecloud.engine.http

import app.devicecloud.engine.protocol.v1.ProtocolException
import app.devicecloud.engine.protocol.v1.ProtocolInfo
import kotlin.time.Duration
import kotlin.time.Duration.Companion.minutes
import okhttp3.Interceptor
import okhttp3.Response
import org.json.JSONException
import org.json.JSONObject

/**
 * Keeps each family of requests under 80 % of the limit the server publishes in `GET /api/backup/protocol`; every read of it
 * recalculates the budget. Until the first one, the limits of the protocol apply.
 */
internal class RateBudgetInterceptor(private val state: ChannelState, private val clock: ChannelClock) : Interceptor {
    private val backup = RequestBudget(clock, published = 60)
    private val transfers = RequestBudget(clock, published = 600)

    override fun intercept(chain: Interceptor.Chain): Response {
        val request = chain.request()
        val route = state.route(request)
        when {
            route == null -> Unit
            route.isTransfer -> transfers.acquire(chain::isCanceled)
            route.isBackup -> backup.acquire(chain::isCanceled)
        }
        // It may have been rejected while this request waited.
        state.throwIfUnsupported(route)

        val response = chain.proceed(request)
        if (route?.path == Route.LIMITS && response.code == 200) learn(response)
        return response
    }

    private fun learn(response: Response) {
        try {
            val limits = ProtocolInfo.fromJson(JSONObject(response.peekBody(MAX_LIMITS_BYTES).string())).limits
            backup.publish(limits.requestsPerMinute)
            transfers.publish(limits.tusRequestsPerMinute)
        } catch (e: JSONException) {
            // Not the expected document: the current budgets stay, and its reader reports it.
        } catch (e: ProtocolException) {
        }
    }

    private companion object {
        const val MAX_LIMITS_BYTES = 64L * 1024
    }
}

/**
 * A token bucket whose tokens come back one minute after being spent, so that no window of one minute holds more than
 * `floor(published * 0.8)` requests.
 */
internal class RequestBudget(private val clock: ChannelClock, published: Int) {
    private val spent = ArrayDeque<Duration>()
    private var allowed = allowed(published)

    @Synchronized
    fun publish(limit: Int) {
        if (limit > 0) allowed = allowed(limit)
    }

    fun acquire(isCancelled: () -> Boolean) {
        while (true) {
            val wait = take() ?: return
            clock.sleep(wait, isCancelled)
        }
    }

    /** Takes a token, or returns how long until one comes back. */
    @Synchronized
    private fun take(): Duration? {
        val now = clock.elapsed()
        while (spent.isNotEmpty() && now - spent.first() >= WINDOW) spent.removeFirst()
        if (spent.size < allowed) {
            spent.addLast(now)
            return null
        }
        return WINDOW - (now - spent[spent.size - allowed])
    }

    private fun allowed(published: Int) = maxOf(1, (published * FRACTION).toInt())

    private companion object {
        const val FRACTION = 0.8
        val WINDOW = 1.minutes
    }
}
