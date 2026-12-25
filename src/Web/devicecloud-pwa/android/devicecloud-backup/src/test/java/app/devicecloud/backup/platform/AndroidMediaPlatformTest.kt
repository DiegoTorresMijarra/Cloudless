package app.devicecloud.backup.platform

import android.Manifest
import android.app.AppOpsManager
import android.content.ContentProvider
import android.content.ContentValues
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.Bundle
import android.os.CancellationSignal
import android.os.Environment
import android.os.ParcelFileDescriptor
import android.provider.MediaStore
import androidx.test.core.app.ApplicationProvider
import java.io.File
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowEnvironment

/** A MediaStore that records what it is asked and answers with fixed rows. */
class RecordingMediaProvider : ContentProvider() {
    val queries = mutableListOf<Pair<Uri, Bundle?>>()
    var rows: List<List<Any?>> = emptyList()
    var file: File? = null
    val opened = mutableListOf<Uri>()

    /** As MediaStore without the location permission: it has no original to give. */
    var locationDenied = false

    override fun onCreate() = true

    override fun query(uri: Uri, projection: Array<out String>?, queryArgs: Bundle?, signal: CancellationSignal?): Cursor {
        queries += uri to queryArgs
        return MatrixCursor(COLUMNS).apply { rows.forEach { addRow(it) } }
    }

    override fun query(
        uri: Uri,
        projection: Array<out String>?,
        selection: String?,
        selectionArgs: Array<out String>?,
        sortOrder: String?,
    ): Cursor = query(uri, projection, Bundle().apply { putString("android:query-arg-sql-selection", selection) }, null)

    override fun call(method: String, arg: String?, extras: Bundle?): Bundle =
        Bundle().apply { putString(android.content.Intent.EXTRA_TEXT, "V-$method") }

    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
        opened += uri
        if (locationDenied && MediaStore.getRequireOriginal(uri)) {
            throw UnsupportedOperationException("Caller must hold ACCESS_MEDIA_LOCATION permission to access original")
        }
        return ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY)
    }

    override fun getType(uri: Uri): String? = null

    override fun insert(uri: Uri, values: ContentValues?): Uri? = null

    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?) = 0

    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<out String>?) = 0

    companion object {
        val COLUMNS = arrayOf(
            "_id", "relative_path", "_display_name", "_size", "date_modified", "date_added", "is_pending", "_data",
        )
    }
}

/** The Android side of the MediaStore adapter: permissions, queries, folders on disk. */
@RunWith(RobolectricTestRunner::class)
class AndroidMediaPlatformTest {
    private val context = ApplicationProvider.getApplicationContext<android.app.Application>()
    private val platform = AndroidMediaPlatform(context)
    private lateinit var provider: RecordingMediaProvider

    @Before
    fun setUp() {
        provider = Robolectric.setupContentProvider(RecordingMediaProvider::class.java, MediaStore.AUTHORITY)
    }

    private fun grant(vararg permissions: String) = shadowOf(context).grantPermissions(*permissions)

    @Test
    @Config(sdk = [32])
    fun untilApi32TheStoragePermissionGivesFullAccess() {
        val before = platform.access()
        grant(Manifest.permission.READ_EXTERNAL_STORAGE)

        assertEquals(listOf(MediaAccess.Denied, MediaAccess.Full), listOf(before, platform.access()))
    }

    @Test
    @Config(sdk = [33])
    fun sinceApi33BothMediaPermissionsAreNeeded() {
        grant(Manifest.permission.READ_MEDIA_IMAGES)
        val images = platform.access()
        grant(Manifest.permission.READ_MEDIA_VIDEO)

        assertEquals(listOf(MediaAccess.Partial, MediaAccess.Full), listOf(images, platform.access()))
    }

    @Test
    @Config(sdk = [36])
    fun selectedPhotosOnlyArePartialAccess() {
        val none = platform.access()
        grant("android.permission.READ_MEDIA_VISUAL_USER_SELECTED")

        assertEquals(listOf(MediaAccess.Denied, MediaAccess.Partial), listOf(none, platform.access()))
    }

    @Test
    @Config(sdk = [29])
    fun theOriginalsNeedTheLocationPermission() {
        val before = platform.originalsReadable()
        grant(Manifest.permission.ACCESS_MEDIA_LOCATION)

        assertEquals(listOf(false, true), listOf(before, platform.originalsReadable()))
    }

    @Test
    @Config(sdk = [33])
    fun untilApi33TheAccessToAllFilesDoesNotGiveTheOriginals() {
        ShadowEnvironment.addExternalDir("primary")
        allFilesAccess(AppOpsManager.MODE_ALLOWED)

        assertFalse(platform.originalsReadable())
    }

    @Test
    @Config(sdk = [36])
    fun sinceApi34TheAccessToAllFilesGivesTheOriginals() {
        // The framework asks about the first external directory of the user.
        ShadowEnvironment.addExternalDir("primary")
        allFilesAccess(AppOpsManager.MODE_ERRORED)
        val before = platform.originalsReadable()
        allFilesAccess(AppOpsManager.MODE_ALLOWED)

        assertEquals(listOf(false, true), listOf(before, platform.originalsReadable()))
    }

    private fun allFilesAccess(mode: Int) = shadowOf(context.getSystemService(AppOpsManager::class.java))
        .setMode("android:manage_external_storage", context.applicationInfo.uid, context.packageName, mode)

    @Test
    fun theMediaQueryReadsImagesAndVideosOfTheVolume() {
        provider.rows = listOf(
            listOf(7, "DCIM/Camera/", "a.jpg", 10, 100, 90, 0, "/x/a.jpg"),
            listOf(8, "", "b.mp4", null, null, 90, 1, "/x/b.mp4"),
        )

        val rows = platform.media("1a2b-3c4d")?.use { cursor -> cursor.count to generateSequence(cursor::next).toList() }

        assertEquals(
            2 to listOf(
                MediaRow(7, "DCIM/Camera", "a.jpg", 10, 100, 90, false),
                MediaRow(8, "", "b.mp4", null, null, 90, true),
            ),
            rows,
        )
        val (uri, args) = provider.queries.single()
        assertEquals("content://media/1a2b-3c4d/file", uri.toString())
        assertEquals("media_type IN (?, ?)", args?.getString("android:query-arg-sql-selection"))
    }

    @Test
    fun aFolderQueryIncludesPendingItems() {
        platform.folderRows("external_primary", "DCIM")?.close()

        val args = provider.queries.singleOrNull()?.second

        assertEquals(MediaStore.MATCH_INCLUDE, args?.getInt("android:query-arg-match-pending"))
    }

    @Test
    @Config(sdk = [29])
    fun aFolderQueryOfApi29AsksForPendingItemsInTheUri() {
        platform.folderRows("external_primary", "DCIM")?.close()

        val uri = provider.queries.singleOrNull()?.first

        assertEquals("1", uri?.getQueryParameter("includePending"))
    }

    @Test
    fun anItemIsLookedUpByItsIdAmongTheVisibleOnes() {
        provider.rows = listOf(listOf(7, "DCIM/", "a.jpg", 10, 100, 90, 0, "/x/a.jpg"))

        val names = platform.row("external_primary", 7)?.use { rows -> generateSequence(rows::next).map { it.name }.toList() }

        assertEquals(listOf("a.jpg"), names)
        val (uri, args) = provider.queries.single()
        assertEquals("content://media/external_primary/file", uri.toString())
        assertEquals("_id = ?", args?.getString("android:query-arg-sql-selection"))
    }

    @Test
    fun theVersionOfAVolumeComesFromMediaStore() {
        assertTrue(platform.version("external_primary").startsWith("V-"))
    }

    @Test
    fun sinceApi30MediaFilesAreListedByPath() {
        assertTrue(platform.directFileAccess())
    }

    @Test
    @Config(sdk = [29])
    fun theFoldersOfThePrimaryVolumeAreListedFromDisk() {
        val folder = File(Environment.getExternalStorageDirectory(), "DCIM").apply { mkdirs() }
        File(folder, "a.jpg").writeText("a")

        assertEquals(listOf("a.jpg"), platform.list("external_primary", "DCIM"))
        assertTrue(platform.isDirectory("external_primary", "DCIM"))
        assertEquals(null, platform.list("external_primary", "Gone"))
    }

    @Test
    fun anItemIsOpenedByItsIdWithItsSize() {
        provider.file = File(context.cacheDir, "a.jpg").apply { writeText("original") }

        val opened = runCatching { platform.open("external_primary", 7) }.getOrNull()

        assertEquals("original" to 8L, opened?.let { media -> media.stream.use { String(it.readBytes()) } to media.size })
    }

    @Test
    fun theOriginalBytesAreAskedForWithTheirLocation() {
        provider.file = File(context.cacheDir, "a.jpg").apply { writeText("original") }

        platform.open("external_primary", 7).stream.close()

        assertEquals(listOf(true), provider.opened.map { MediaStore.getRequireOriginal(it) })
    }

    @Test
    fun aCopyWithoutItsLocationIsNeverGivenAsTheFile() {
        provider.file = File(context.cacheDir, "a.jpg").apply { writeText("redacted") }
        provider.locationDenied = true

        val refused = runCatching { platform.open("external_primary", 7).stream.close() }.exceptionOrNull()

        assertEquals(UnsupportedOperationException::class.java, refused?.javaClass)
    }
}
