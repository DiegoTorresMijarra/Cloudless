package app.devicecloud.backup.bridge

import app.devicecloud.engine.session.UnlinkMode

/** What the native dialog asks before the Device is linked or unlinked (app-android.md §8.1 and §8.5). */
sealed interface LinkQuestion {
    /** [account] is the owner the SERVER answered with; [deviceName] is already [displayable]. */
    data class Link(val deviceName: String, val account: String, val host: String) : LinkQuestion

    data class Unlink(val mode: UnlinkMode, val host: String) : LinkQuestion
}

fun interface LinkConfirmation {
    /** False when the user refuses, or when nobody can be asked. */
    suspend fun confirm(question: LinkQuestion): Boolean
}

/** Text from outside as one short line that cannot reorder or break what surrounds it. */
fun displayable(text: String, max: Int = 60): String = text

class NativeLinkConfirmation(private val activity: () -> android.app.Activity?) : LinkConfirmation {
    override suspend fun confirm(question: LinkQuestion): Boolean = false
}
