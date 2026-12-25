package app.devicecloud.backup.bridge

import android.Manifest
import android.app.Activity
import android.app.Application
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.Process
import android.os.UserHandle
import android.os.storage.StorageManager
import android.provider.DocumentsContract
import android.provider.Settings
import androidx.test.core.app.ApplicationProvider
import app.devicecloud.backup.platform.PathAccess
import com.getcapacitor.JSObject
import java.io.File
import java.util.concurrent.atomic.AtomicBoolean
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.shadows.StorageVolumeBuilder

private const val STORAGE = "com.android.externalstorage.documents"
private const val DOWNLOADS = "com.android.providers.downloads.documents"

@RunWith(RobolectricTestRunner::class)
class SourceDialogsTest {
    private val context: Application = ApplicationProvider.getApplicationContext()
    private var allFiles = false
    private val roots = mutableMapOf("primary" to "/sdcard", "home" to "/sdcard/Documents", "1A2B-3C4D" to "/storage/1A2B-3C4D")
    private val paths = object : PathAccess(context) {
        override fun canRead() = allFiles
        override fun root(volumeId: String) = roots[volumeId]
        override fun canonical(path: String) = path.replaceFirst("/sdcard", "/storage/emulated/0")
    }
    private val open = AtomicBoolean()
    private val pickers = mutableListOf<Intent>()
    private val requested = mutableListOf<String>()
    private val blocked = mutableSetOf<String>()
    private var launchFails = false
    private val dialogs = SourceDialogs(
        context, paths, open,
        launchPicker = { _, intent -> if (launchFails) throw android.content.ActivityNotFoundException() else pickers += intent },
        requestMedia = { _, alias -> requested += alias },
        blocked = blocked::contains,
    )

    private fun tree(id: String, authority: String = STORAGE): Uri = DocumentsContract.buildTreeDocumentUri(authority, id)

    private fun document(id: String, authority: String = STORAGE): Uri = DocumentsContract.buildDocumentUri(authority, id)

    private fun held() = context.contentResolver.persistedUriPermissions.map { it.uri.toString() }

    private fun call(regrantFor: String? = null) =
        RecordingCall(JSObject().apply { regrantFor?.let { put("regrantFor", it) } })

    private fun pick(kind: PickKind, uri: Uri?, regrantFor: String? = null, result: Int = Activity.RESULT_OK): RecordingCall {
        val call = call(regrantFor)
        runCatching { dialogs.pick(call, kind) }.exceptionOrNull()?.let { call.reject("", (it as BridgeError).code.orEmpty()) }
        if (call.ended == 0) dialogs.onPicked(result, uri?.let { Intent().setData(it) })
        return call
    }

    private fun values(call: RecordingCall, vararg names: String) = names.map { call.resolved?.opt(it) } + call.code

    @Test
    fun returnsTheTreeUriAsItIsAndKeepsItsPermission() {
        val uri = tree("primary:Documents/Año 1")

        val call = pick(PickKind.Folder, uri)

        assertEquals(listOf(uri.toString(), "Año 1", true, null), values(call, "clientPath", "displayName", "local"))
        assertEquals(listOf(uri.toString()), held())
        assertEquals(Intent.ACTION_OPEN_DOCUMENT_TREE, pickers.single().action)
        assertTrue(pickers.single().getBooleanExtra(Intent.EXTRA_LOCAL_ONLY, false))
    }

    @Test
    fun returnsTheDocumentUriOfAFileAndKeepsItsPermission() {
        val uri = document("home:informe.pdf")

        val call = pick(PickKind.Document, uri)

        assertEquals(listOf(uri.toString(), "informe.pdf", null), values(call, "clientPath", "displayName"))
        assertEquals(listOf(uri.toString()), held())
        val picker = pickers.single()
        assertEquals(listOf(Intent.ACTION_OPEN_DOCUMENT, "*/*"), listOf(picker.action, picker.type))
        assertTrue(picker.hasCategory(Intent.CATEGORY_OPENABLE))
    }

    @Test
    fun givesTheCanonicalDirectPathOfAFolderWithAllFilesAccessAndSpendsNoPermission() {
        allFiles = true

        val paths = listOf("primary:DCIM", "home:fotos", "1A2B-3C4D:DCIM/Camera").map {
            pick(PickKind.Folder, tree(it)).resolved?.opt("clientPath")
        }

        assertEquals(
            listOf("/storage/emulated/0/DCIM", "/storage/emulated/0/Documents/fotos", "/storage/1A2B-3C4D/DCIM/Camera"),
            paths,
        )
        assertEquals(emptyList<String>(), held())
    }

    @Test
    fun givesTheDirectPathOfAFileWithAllFilesAccess() {
        allFiles = true

        val call = pick(PickKind.Document, document("primary:Documents/informe.pdf"))

        assertEquals("/storage/emulated/0/Documents/informe.pdf", call.resolved?.opt("clientPath"))
        assertEquals(emptyList<String>(), held())
    }

    @Test
    fun keepsTheUriOfAVolumeThatIsNotMounted() {
        allFiles = true
        val uri = tree("FFFF-0000:DCIM")

        assertEquals(uri.toString(), pick(PickKind.Folder, uri).resolved?.opt("clientPath"))
        assertEquals(listOf(uri.toString()), held())
    }

    @Test
    fun rejectsWhatIsNotOfTheStorageProvider() {
        val codes = listOf(
            pick(PickKind.Document, document("msf:12", DOWNLOADS)),
            pick(PickKind.Folder, tree("downloads", DOWNLOADS)),
            pick(PickKind.Folder, tree("abc", "com.google.android.apps.docs.storage")),
            pick(PickKind.Folder, Uri.parse("file:///sdcard/DCIM")),
        ).map { it.code }

        assertEquals(List(4) { "unsupported_provider" }, codes)
        assertEquals(emptyList<String>(), held())
    }

    @Test
    fun rejectsProtectedFoldersAndDotSegments() {
        allFiles = true

        val codes = listOf(
            "primary:Android/data", "primary:Android/obb/x", "primary:android/DATA/x",
            "primary:a/../b", "primary:./a", "primary:a//b",
        ).map { pick(PickKind.Folder, tree(it)).code }

        assertEquals(List(6) { "unsupported_provider" }, codes)
        assertEquals(emptyList<String>(), held())
    }

    @Test
    fun aRegrantAcceptsOnlyTheSameUriByteForByte() {
        allFiles = true
        val source = tree("primary:Fotos").toString()

        val same = pick(PickKind.Folder, Uri.parse(source), regrantFor = source)

        assertEquals(listOf(source, null), values(same, "clientPath"))
        assertEquals(listOf(source), held())
        assertEquals(
            document("primary:Fotos"),
            pickers.single().getParcelableExtra<Uri>(DocumentsContract.EXTRA_INITIAL_URI),
        )
    }

    @Test
    fun aRegrantOfAnotherFolderChangesNothingAndKeepsNoPermission() {
        val source = tree("primary:Fotos").toString()
        // The same folder written another way is not the same source.
        val others = listOf(tree("primary:fotos"), Uri.parse(source.replace("%3A", "%3a")), tree("primary:Otra"))

        val codes = others.map { pick(PickKind.Folder, it, regrantFor = source).code }

        assertEquals(List(3) { "regrant_mismatch" }, codes)
        assertEquals(emptyList<String>(), held())
    }

    @Test
    fun aRegrantOfSomethingThatNoPickerGivesOpensNothing() {
        val codes = listOf(
            "content://media/external/file",
            "/storage/emulated/0/DCIM",
            tree("x", DOWNLOADS).toString(),
            document("primary:a.pdf").toString(),
        ).map { pick(PickKind.Folder, null, regrantFor = it).code }

        assertEquals(List(4) { "regrant_mismatch" }, codes)
        assertEquals(emptyList<Intent>(), pickers)
        assertEquals(false, open.get())
    }

    @Test
    fun aCancelledPickerEndsTheCallAndKeepsNothing() {
        val cancelled = pick(PickKind.Folder, null, result = Activity.RESULT_CANCELED)
        val empty = pick(PickKind.Folder, null)

        assertEquals(listOf("cancelled_by_user", "cancelled_by_user"), listOf(cancelled.code, empty.code))
        assertEquals(emptyList<String>(), held())
        assertEquals(false, open.get())
    }

    @Test
    fun opensOneDialogAtATime() {
        val first = call().also { dialogs.pick(it, PickKind.Folder) }

        val second = runCatching { dialogs.pick(call(), PickKind.Document) }.exceptionOrNull()
        val media = runCatching { dialogs.requestMedia(call()) }.exceptionOrNull()

        assertEquals(List(2) { "cancelled_by_user" }, listOf(second, media).map { (it as? BridgeError)?.code })
        assertEquals(listOf(1, 0, 0), listOf(pickers.size, requested.size, first.ended))
    }

    @Test
    fun doesNotOpenOverADialogOfTheLink() {
        open.set(true)

        val refused = runCatching { dialogs.pick(call(), PickKind.Folder) }.exceptionOrNull()

        assertEquals("cancelled_by_user", (refused as? BridgeError)?.code)
        assertTrue("The dialog of the link was let go", open.get())
    }

    @Test
    fun aPickerThatCannotBeOpenedLeavesNoDialogOpen() {
        launchFails = true

        val refused = runCatching { dialogs.pick(call(), PickKind.Folder) }.exceptionOrNull()

        assertTrue("Not refused: $refused", refused is BridgeError)
        assertEquals(false, open.get())
    }

    @Test
    fun aDestroyedScreenEndsItsCallAndItsDialog() {
        val call = call().also { dialogs.pick(it, PickKind.Folder) }

        dialogs.dispose()

        assertEquals(listOf("cancelled_by_user", false), listOf(call.code, open.get()))
    }

    @Test
    fun aResultThatNothingAskedForKeepsNoPermission() {
        dialogs.onPicked(Activity.RESULT_OK, Intent().setData(tree("primary:DCIM")))

        assertEquals(emptyList<String>(), held())
    }

    @Test
    @Config(sdk = [33])
    fun knowsTheFolderOfEachMountedVolume() {
        val storage = shadowOf(context.getSystemService(StorageManager::class.java))
        fun volume(id: String, folder: String, primary: Boolean, uuid: String?, state: String) = storage.addStorageVolume(
            StorageVolumeBuilder(id, File(folder), id, UserHandle.getUserHandleForUid(Process.myUid()), state)
                .setIsPrimary(primary).setFsUuid(uuid).build(),
        )
        volume("emulated", "/storage/emulated/0", true, null, Environment.MEDIA_MOUNTED)
        volume("card", "/storage/1A2B-3C4D", false, "1A2B-3C4D", Environment.MEDIA_MOUNTED)
        volume("gone", "/storage/0000-0000", false, "0000-0000", Environment.MEDIA_UNMOUNTED)
        val internal = Environment.getExternalStorageDirectory().path

        val roots = listOf("primary", "home", "1A2B-3C4D", "0000-0000", "FFFF-0000").map(PathAccess(context)::root)

        assertEquals(listOf(internal, "$internal/Documents", "/storage/1A2B-3C4D", null, null), roots)
    }

    @Test
    fun opensTheListOfAppsWhenTheScreenOfTheAppDoesNotExist() {
        val started = mutableListOf<String?>()

        dialogs.openAllFilesSettings {
            started += it.action
            if (started.size == 1) throw android.content.ActivityNotFoundException()
        }

        assertEquals(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION, started.last())
    }

    private fun answered(vararg granted: String): RecordingCall {
        val call = call().also(dialogs::requestMedia)
        shadowOf(context).grantPermissions(*granted)
        dialogs.onMediaAnswered(call)
        return call
    }

    private fun media(call: RecordingCall) =
        listOf(call.resolved?.opt("missingPermissions")?.toString(), call.resolved?.opt("blocked"))

    @Test
    @Config(sdk = [33])
    fun asksForTheMediaAndTheirLocationTogether() {
        val call = answered(
            Manifest.permission.READ_MEDIA_IMAGES,
            Manifest.permission.READ_MEDIA_VIDEO,
            Manifest.permission.ACCESS_MEDIA_LOCATION,
        )

        assertEquals(listOf("[]", false), media(call))
        assertEquals(listOf("media33"), requested)
        assertEquals(false, open.get())
    }

    @Test
    fun asksForTheAliasOfTheAndroidVersion() {
        listOf(29, 32, 33, 34, 36).map { SourceDialogs.mediaAlias(it) }.let {
            assertEquals(listOf("mediaLegacy", "mediaLegacy", "media33", "media34", "media34"), it)
        }
    }

    @Test
    @Config(sdk = [33])
    fun saysThatTheLocationIsMissing() {
        val call = answered(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)

        assertEquals(listOf("""["media_location"]""", false), media(call))
    }

    @Test
    @Config(sdk = [36])
    fun saysThatOnlySomeMediaAreGiven() {
        val call = answered(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED, Manifest.permission.ACCESS_MEDIA_LOCATION)

        assertEquals(listOf("""["media_partial"]""", false), media(call))
    }

    @Test
    @Config(sdk = [33])
    fun tellsADenialFromOneThatTheSystemNoLongerAsks() {
        val once = answered()
        blocked += Manifest.permission.READ_MEDIA_IMAGES
        val forGood = answered()

        assertEquals("""["media","media_location"]""", once.resolved?.opt("missingPermissions")?.toString())
        assertEquals(listOf(false, true), listOf(once, forGood).map { it.resolved?.opt("blocked") })
    }

    @Test
    @Config(sdk = [33])
    fun allFilesAccessIsOfferedSinceAndroid11() {
        val denied = dialogs.allFilesAccess()
        allFiles = true

        assertEquals(
            listOf(false, true, true, true),
            listOf(denied, dialogs.allFilesAccess()).flatMap { listOf(it.opt("granted"), it.opt("available")) },
        )
    }

    @Test
    @Config(sdk = [Build.VERSION_CODES.Q])
    fun onAndroid10AllFilesAccessIsOfferedOnlyWithLegacyStorage() {
        var legacy = false
        val dialogs = SourceDialogs(context, paths, open, { _, _ -> }, { _, _ -> }, { false }, legacyStorage = { legacy })
        val without = dialogs.allFilesAccess()
        legacy = true

        assertEquals(listOf(false, true), listOf(without, dialogs.allFilesAccess()).map { it.opt("available") })
        assertEquals(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, dialogs.allFilesSettings().action)
    }

    @Test
    @Config(sdk = [33])
    fun opensTheAllFilesAccessSettingsOfThisApp() {
        val intent = dialogs.allFilesSettings()

        assertEquals(
            listOf(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, "package:${context.packageName}"),
            listOf(intent.action, intent.dataString),
        )
    }
}
