package app.devicecloud.backup.architecture

import java.io.File
import org.junit.Assert.assertEquals
import org.junit.Test
import org.robolectric.internal.dependency.DependencyJar
import org.robolectric.internal.dependency.DependencyResolver
import org.robolectric.plugins.DefaultSdkProvider

/** The tests run offline, with the jars that Gradle resolved: they have to be the ones Robolectric asks for. */
class RobolectricOfflineJarTest {
    @Test
    fun theResolvedAndroidJarsAreTheOnesThatRobolectricAsksFor() {
        val asked = mutableListOf<DependencyJar>()
        // Robolectric checks that the resolved file exists; any file does.
        val anyJar = File.createTempFile("android-all", ".jar").apply { deleteOnExit() }
        val provider = DefaultSdkProvider(
            DependencyResolver { jar ->
                asked += jar
                anyJar.toURI().toURL()
            },
        )
        val resolved = checkNotNull(System.getProperty("devicecloud.robolectric.android-all")).split(",")
            .associate { it.substringBefore('=').toInt() to it.substringAfter('=') }

        // The level of src/test/resources/robolectric.properties and those of the @Config of the tests.
        assertEquals(setOf(29, 32, 33, 36), resolved.keys)
        resolved.forEach { (level, version) ->
            asked.clear()
            provider.sdks.single { it.apiLevel == level }.jarPath
            val wanted = asked.single().version
            assertEquals("Set robolectricAndroidAllSdk$level = \"$wanted\" in gradle/libs.versions.toml", wanted, version)
        }
    }
}
