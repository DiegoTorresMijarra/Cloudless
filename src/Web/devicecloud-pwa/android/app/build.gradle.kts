import org.jetbrains.kotlin.gradle.dsl.JvmTarget

// The shell. `npx cap sync android` also writes capacitor.build.gradle; it is not applied
// because Gradle dependencies are declared here and audited against the allowlist.
plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.android)
}

// A release gives the version of its tag to both (scripts/android-release.sh version-code, backup.md 16.3).
val releaseVersionName = providers.gradleProperty("devicecloud.versionName")
val releaseVersionCode = providers.gradleProperty("devicecloud.versionCode")
require(releaseVersionName.isPresent == releaseVersionCode.isPresent) {
    "devicecloud.versionName and devicecloud.versionCode go together"
}

android {
    namespace = "app.devicecloud.android"
    compileSdk = rootProject.extra["compileSdkVersion"] as Int

    defaultConfig {
        applicationId = "app.devicecloud.android"
        minSdk = rootProject.extra["minSdkVersion"] as Int
        targetSdk = rootProject.extra["targetSdkVersion"] as Int
        versionCode = releaseVersionCode.orNull?.toInt() ?: 1
        versionName = releaseVersionName.orNull ?: "0.1.0"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    // What the instrumented tests of both modules share.
    sourceSets {
        getByName("androidTest").java.srcDir("../androidTestShared/java")
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_21
        targetCompatibility = JavaVersion.VERSION_21
    }
}

kotlin {
    compilerOptions { jvmTarget = JvmTarget.JVM_21 }
}

/**
 * The certificate authority of the instrumented tests (app-android.md §16), new in every clean build:
 * debug builds trust it, the test APK carries a `localhost` certificate signed by it, and its private
 * key is deleted as soon as that one is signed.
 */
abstract class TestAuthorityTask : DefaultTask() {
    @get:OutputDirectory abstract val resources: DirectoryProperty

    @get:OutputDirectory abstract val assets: DirectoryProperty

    @get:Inject abstract val processes: ExecOperations

    @TaskAction
    fun generate() {
        val work = temporaryDir.apply { listFiles()?.forEach { it.delete() } }
        val authority = File(work, "ca.p12")
        val leaf = File(work, "leaf.p12")
        val request = File(work, "leaf.csr")
        val signed = File(work, "leaf.pem")
        val certificate = resources.file("raw/devicecloud_test_ca.pem").get().asFile
        certificate.parentFile.mkdirs()
        val names = "san=dns:localhost,ip:127.0.0.1"
        val key = arrayOf("-genkeypair", "-keyalg", "EC", "-groupname", "secp256r1", "-validity", "3650")

        keytool(authority, *key, "-alias", "ca", "-dname", "CN=Device Cloud test CA", "-ext", "bc:c=ca:true",
            "-ext", "ku:c=keyCertSign")
        keytool(authority, "-exportcert", "-alias", "ca", "-rfc", "-file", certificate.path)
        keytool(leaf, *key, "-alias", "leaf", "-dname", "CN=localhost")
        keytool(leaf, "-certreq", "-alias", "leaf", "-file", request.path)
        keytool(authority, "-gencert", "-alias", "ca", "-infile", request.path, "-outfile", signed.path, "-rfc",
            "-validity", "3650", "-ext", names, "-ext", "eku=serverAuth")
        keytool(leaf, "-importcert", "-alias", "ca", "-file", certificate.path, "-noprompt")
        keytool(leaf, "-importcert", "-alias", "leaf", "-file", signed.path)
        leaf.copyTo(assets.file("devicecloud_test_leaf.p12").get().asFile, overwrite = true)
        work.listFiles()?.forEach { it.delete() }
    }

    private fun keytool(store: File, vararg arguments: String) {
        processes.exec {
            // The legacy PKCS12 encryption is the one the oldest supported Android reads.
            commandLine(
                System.getProperty("java.home") + "/bin/keytool",
                "-J-Dkeystore.pkcs12.legacy",
                *arguments,
                "-keystore", store.path, "-storetype", "PKCS12", "-storepass", "changeit",
            )
        }
    }
}

androidComponents {
    onVariants(selector().withBuildType("debug")) { variant ->
        val authority = tasks.register<TestAuthorityTask>("generateTestAuthority")
        variant.sources.res?.addGeneratedSourceDirectory(authority, TestAuthorityTask::resources)
        variant.androidTest?.sources?.assets?.addGeneratedSourceDirectory(authority, TestAuthorityTask::assets)
    }
}

dependencies {
    implementation(project(":devicecloud-backup"))
    implementation(project(":capacitor-android"))
    implementation(libs.androidx.appcompat)
    implementation(libs.androidx.webkit)

    androidTestImplementation(libs.junit)
    androidTestImplementation(libs.androidx.test.core)
    androidTestImplementation(libs.androidx.test.runner)
    androidTestImplementation(libs.androidx.test.ext.junit)
    androidTestImplementation(libs.androidx.test.uiautomator)
    androidTestImplementation(libs.mockwebserver)
}
