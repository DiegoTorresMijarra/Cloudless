package app.devicecloud.backup.bridge

import android.app.Activity
import android.text.BidiFormatter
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

/**
 * Text from outside as one short line that cannot reorder or break what surrounds it, nor close the quotes around it.
 * What only looks blank, or marks with nothing under them, leave no text.
 */
fun displayable(text: String, max: Int = 60): String {
    val clean = StringBuilder()
    var marks = 0
    text.codePoints().forEach { point ->
        val type = Character.getType(point).toByte()
        when {
            point == '«'.code || point == '»'.code -> Unit
            type in BLANKED || point in LOOK_BLANK -> clean.append(' ')
            type in MARKS -> {
                if (clean.isNotEmpty() && clean.last() != ' ' && ++marks <= MAX_MARKS) clean.appendCodePoint(point)
                return@forEach
            }
            else -> clean.appendCodePoint(point)
        }
        marks = 0
    }
    val line = clean.toString().replace(SPACES, " ").trim()
    if (line.codePointCount(0, line.length) <= max) return line
    return line.substring(0, line.offsetByCodePoints(0, max - 1)) + "…"
}

/** Without any quote mark: for a text that must not look as if it ended and something else followed. */
internal fun unquoted(text: String): String {
    val clean = StringBuilder()
    text.codePoints().forEach { point ->
        val type = Character.getType(point).toByte()
        if (type != Character.INITIAL_QUOTE_PUNCTUATION && type != Character.FINAL_QUOTE_PUNCTUATION && point !in QUOTES) {
            clean.appendCodePoint(point)
        }
    }
    return clean.toString()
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

/** Letters, symbols and marks that draw nothing: Hangul fillers, the blank braille cell and invisible joiners. */
private val LOOK_BLANK = setOf(0x034F, 0x115F, 0x1160, 0x17B4, 0x17B5, 0x2800, 0x3164, 0xFFA0)

private val MARKS = setOf(Character.NON_SPACING_MARK, Character.COMBINING_SPACING_MARK, Character.ENCLOSING_MARK)

/** Enough for the scripts that stack marks, too few to climb over the lines around. */
private const val MAX_MARKS = 3

/** The quote marks that are not of the initial or final categories. */
private val QUOTES: Set<Int> = "\"'`´＂＇｀‚‛„‟「」『』｢｣〝〞〟′″‴‵‶‷ʹʺʻʼʽ❛❜❝❞❟⹂".codePoints().toArray().toSet()

private val SPACES = Regex(" +")

/** Keeps the direction of a text from moving its label or the lines around it. */
private fun isolated(text: String): String = BidiFormatter.getInstance(false).unicodeWrap(text)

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
                    isolated(question.account.ifEmpty { activity.getString(R.string.link_unknown_account) }),
                    isolated(question.host),
                    isolated(question.deviceName),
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
