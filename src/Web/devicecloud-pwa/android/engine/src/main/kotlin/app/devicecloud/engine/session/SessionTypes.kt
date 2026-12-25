package app.devicecloud.engine.session

import java.io.IOException
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds

/** What the Device is for the server, as far as the engine knows (app-android.md §9, `credentialState`). */
enum class SessionState {
    None,
    LinkPendingConfirmation,
    Active,
    RelinkRequired,
    LinkOutcomeUnknown,
    CredentialUnreadable,
    ProtocolUnsupported,
    CredentialNotPersisted,
}

/** The account that will own the Device, to be shown before the link is confirmed; an old server sends neither name. */
data class LinkedAccount(val deviceId: String, val ownerUserName: String?, val ownerDisplayName: String?)

data class SessionStatus(val state: SessionState, val account: LinkedAccount? = null)

enum class UnlinkMode { Relink, Revoke, Local }

/** `TokenRequestTimeout` and `RequestTimeout` (app-android.md §15), and how long the check before a refresh may take. */
data class SessionTimeouts(val token: Duration = 4.seconds, val link: Duration = 100.seconds, val probe: Duration = 10.seconds)

/** There is no confirmed link, so there is no token to give. */
class NotLinked : IOException("The Device is not linked.")

/** The server no longer accepts the credential: only a new link code helps. */
class RelinkRequired : IOException("The Device has to be linked again.")

/** The link code was sent and no usable answer came back: it may be spent, and it is never sent again. */
class LinkOutcomeUnknown : IOException("The outcome of the link is unknown.")

/** The server answered with new credentials that could not be saved. */
class CredentialNotPersisted(cause: Throwable? = null) : IOException("The credential could not be saved.", cause)

/** The credential could not be read this time; nothing was deleted and a later call reads it again. */
class CredentialNotLoaded(cause: Throwable) : IOException("The credential could not be read.", cause)

/** The refresh got no answer and no more retries are left within the grace; a later call tries again. */
class TokenAnswerLost : IOException("The server did not answer the token request.")
