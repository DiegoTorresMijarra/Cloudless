package app.devicecloud.engine.contract

import app.devicecloud.engine.http.SessionTokens
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import okhttp3.FormBody
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject

private const val AGENT_CLIENT = "devicecloud-agent"
private const val LINK_GRANT = "urn:devicecloud:params:oauth:grant-type:device_link_code"

/** The server started by `server-contract.sh`, set up once per JVM: a superadmin and one linked Device. */
object RealServer {
    val url: String = requireEnv("DC_CONTRACT_SERVER_URL")

    private val http = OkHttpClient.Builder().followRedirects(false).build()
    private val userToken: String by lazy { setUpAndLogin() }
    private val device: Linked by lazy { link() }

    val deviceId: String get() = device.deviceId

    /** The Node of the Device in the personal Space: the target of the Jobs of the tests. */
    val deviceRoot: String by lazy { findDeviceRoot() }

    private class Linked(val deviceId: String, var access: String, var refresh: String)

    /** The session of the Device, with the real refresh grant. */
    val session: SessionTokens = object : SessionTokens {
        override fun accessToken(): String = device.access

        override fun refreshAccessToken(rejected: String): String = synchronized(device) {
            if (device.access == rejected || rejected != device.access) {
                val tokens = token("grant_type" to "refresh_token", "client_id" to AGENT_CLIENT, "refresh_token" to device.refresh)
                device.access = tokens.getString("access_token")
                device.refresh = tokens.getString("refresh_token")
            }
            device.access
        }
    }

    /** A source name is unique within a Device, so every job brings its own. */
    fun createJob(name: String, sourceName: String): String = post(
        "api/backup/jobs",
        JSONObject()
            .put("deviceId", deviceId)
            .put("name", name)
            .put("targetFolderId", deviceRoot)
            .put("sources", JSONArray().put(JSONObject().put("name", sourceName).put("clientPath", "/storage/$sourceName")))
            .put(
                "schedule",
                JSONObject().put("kind", "interval").put("intervalMinutes", 15).put("timeZone", "Etc/UTC")
                    .put("wifiOnly", false).put("chargingOnly", false),
            )
            .put("deleteMode", "propagate"),
    ).getString("id")

    /** The quota of the owner account; null lifts it. */
    fun setOwnerQuota(bytes: Long?) {
        userToken
        val owner = JSONObject(send(authorized("api/me").build())).getString("id")
        val body = JSONObject().put("quotaBytes", bytes ?: JSONObject.NULL).toString().toRequestBody("application/json".toMediaType())
        send(authorized("api/admin/users/$owner/quota").put(body).build())
    }

    /** A link code of the owner account; with [deviceId], to link that Device again (identity.md §6.6). */
    fun linkCode(deviceId: String? = null): String =
        post("api/devices/link-codes", JSONObject().put("deviceId", deviceId ?: JSONObject.NULL)).getString("code")

    /** The status the owner sees: `active`, `relink_required` or `revoked`. */
    fun deviceStatus(id: String): String {
        userToken
        val text = send(authorized("api/devices?includeRevoked=true").build())
        val list = if (text.startsWith("[")) JSONArray(text) else JSONObject(text).getJSONArray("items")
        return (0 until list.length()).map(list::getJSONObject).first { it.getString("id") == id }.getString("status")
    }

    private fun setUpAndLogin(): String {
        val password = "Contract-${random(18)}"
        val setup = JSONObject()
            .put("installationCode", requireEnv("DC_CONTRACT_INSTALLATION_CODE"))
            .put("userName", "contract-root")
            .put("displayName", "Root")
            .put("password", password)
        send(json("api/setup", setup).build())

        val login = json("api/auth/login", JSONObject().put("userName", "contract-root").put("password", password)).build()
        val cookie = http.newCall(login).execute().use { response ->
            check(response.isSuccessful) { "Login answered ${response.code}." }
            response.headers("Set-Cookie").joinToString("; ") { it.substringBefore(';') }
        }
        val verifier = random(32)
        val redirect = "$url/auth/callback"
        val authorize = "$url/connect/authorize".toHttpUrl().newBuilder()
            .addQueryParameter("response_type", "code")
            .addQueryParameter("client_id", "devicecloud-pwa")
            .addQueryParameter("redirect_uri", redirect)
            .addQueryParameter("scope", "openid profile offline_access dc.api")
            .addQueryParameter("state", "st4te")
            .addQueryParameter("nonce", "n0nce")
            .addQueryParameter("code_challenge", base64(MessageDigest.getInstance("SHA-256").digest(verifier.toByteArray())))
            .addQueryParameter("code_challenge_method", "S256")
            .build()
        val code = http.newCall(Request.Builder().url(authorize).header("Cookie", cookie).build()).execute().use { response ->
            val location = checkNotNull(response.header("Location")) { "Authorize answered ${response.code}." }
            checkNotNull(location.toHttpUrl().queryParameter("code")) { "Authorize gave no code." }
        }
        return token(
            "grant_type" to "authorization_code",
            "client_id" to "devicecloud-pwa",
            "code" to code,
            "redirect_uri" to redirect,
            "code_verifier" to verifier,
        ).getString("access_token")
    }

    private fun link(): Linked {
        val code = linkCode()
        val tokens = token(
            "grant_type" to LINK_GRANT,
            "client_id" to AGENT_CLIENT,
            "link_code" to code,
            "device_name" to "contract-phone",
            "platform" to "android",
            "scope" to "offline_access dc.api",
        )
        return Linked(tokens.getString("device_id"), tokens.getString("access_token"), tokens.getString("refresh_token"))
    }

    private fun findDeviceRoot(): String {
        deviceId // Linking creates the Node.
        val spaces = send(authorized("api/spaces").build())
        val list = if (spaces.startsWith("[")) JSONArray(spaces) else JSONObject(spaces).getJSONArray("items")
        for (space in (0 until list.length()).map(list::getJSONObject)) {
            val children = JSONObject(send(authorized("api/nodes/${space.getString("rootNodeId")}/children?limit=200").build()))
                .getJSONArray("items")
            (0 until children.length()).map(children::getJSONObject)
                .firstOrNull { it.optString("deviceId") == deviceId }
                ?.let { return it.getString("id") }
        }
        error("The Device has no Node.")
    }

    private fun token(vararg form: Pair<String, String>): JSONObject {
        val body = FormBody.Builder().apply { form.forEach { add(it.first, it.second) } }.build()
        return JSONObject(send(Request.Builder().url("$url/connect/token").post(body).build()))
    }

    private fun post(route: String, body: JSONObject): JSONObject =
        JSONObject(send(json(route, body).header("Authorization", "Bearer $userToken").build()))

    private fun authorized(route: String) = Request.Builder().url("$url/$route").header("Authorization", "Bearer $userToken")

    private fun json(route: String, body: JSONObject) =
        Request.Builder().url("$url/$route").post(body.toString().toRequestBody("application/json".toMediaType()))

    private fun send(request: Request): String = http.newCall(request).execute().use { response ->
        val text = response.body.string()
        check(response.isSuccessful) { "${request.method} ${request.url.encodedPath} answered ${response.code}: $text" }
        text
    }

    private fun requireEnv(name: String): String =
        checkNotNull(System.getenv(name)) { "$name is not set: run the tests with android/server-contract.sh." }

    private fun random(bytes: Int): String = base64(ByteArray(bytes).also(SecureRandom()::nextBytes))

    private fun base64(bytes: ByteArray): String = Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
}
