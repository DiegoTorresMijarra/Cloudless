package app.devicecloud.backup.bridge

import android.app.Activity
import app.devicecloud.backup.R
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

/** Text from outside as one short line that cannot reorder or break what surrounds it, nor close the quotes around it. */
fun displayable(text: String, max: Int = 60): String {
    val clean = StringBuilder()
    text.codePoints().forEach { point ->
        when {
            point == '«'.code || point == '»'.code -> Unit
            Character.getType(point).toByte() in BLANKED -> clean.append(' ')
            else -> clean.appendCodePoint(point)
        }
    }
    val line = clean.toString().replace(SPACES, " ").trim()
    if (line.codePointCount(0, line.length) <= max) return line
    return line.substring(0, line.offsetByCodePoints(0, max - 1)) + "…"
}

/** Controls, invisible marks (bidirectional ones among them), separators and halves of a character. */
private val BLANKED = setOf(
    Character.CONTROL,
    Character.FORMAT,
    Character.LINE_SEPARATOR,
    Character.PARAGRAPH_SEPARATOR,
    Character.SPACE_SEPARATOR,
    Character.SURROGATE,
    Character.UNASSIGNED,
)

private val SPACES = Regex(" +")

/** The native dialogs of `link` and `unlink`. */
class NativeLinkConfirmation(private val activity: () -> Activity?) : LinkConfirmation {
    override suspend fun confirm(question: LinkQuestion): Boolean {
        val activity = activity() ?: return false
        return when (question) {
            is LinkQuestion.Link -> askNatively(
                activity,
                R.string.link_confirmation_title,
                activity.getString(
                    R.string.link_confirmation_message,
                    question.deviceName,
                    question.account.ifEmpty { activity.getString(R.string.link_unknown_account) },
                    question.host,
                ),
                R.string.link_confirmation_accept,
                R.string.link_confirmation_reject,
            )
            is LinkQuestion.Unlink -> askNatively(
                activity,
                R.string.unlink_confirmation_title,
                activity.getString(
                    when (question.mode) {
                        UnlinkMode.Relink -> R.string.unlink_relink_message
                        UnlinkMode.Revoke -> R.string.unlink_revoke_message
                        UnlinkMode.Local -> R.string.unlink_local_message
                    },
                    question.host,
                ),
                R.string.unlink_confirmation_accept,
                R.string.server_confirmation_cancel,
            )
        }
    }
}
