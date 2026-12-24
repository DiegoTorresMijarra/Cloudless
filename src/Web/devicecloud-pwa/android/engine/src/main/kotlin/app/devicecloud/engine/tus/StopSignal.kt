package app.devicecloud.engine.tus

/** The request to stop of the system or of the person (app-android.md §7.5). */
interface StopSignal {
    val isStopped: Boolean

    /** Runs [action] when the signal is raised, at once if it already was. Closing the answer forgets the action. */
    fun onStop(action: () -> Unit): AutoCloseable
}

class StopController : StopSignal {
    private val actions = mutableListOf<() -> Unit>()

    @Volatile
    override var isStopped = false
        private set

    fun stop(): Unit = TODO()

    override fun onStop(action: () -> Unit): AutoCloseable = TODO()
}
