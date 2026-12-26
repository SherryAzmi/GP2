import java.util.Properties

plugins { id("com.android.application") }

// Where the app connects. Set them in gradle.properties or with -Pmoalejii.url=... ; only https is taken.
fun address(name: String): String {
    val text = providers.gradleProperty(name).orNull.orEmpty().trim().trimEnd('/')
    if (text.isNotEmpty() && !Regex("https://[A-Za-z0-9.-]+(:[0-9]+)?").matches(text)) throw GradleException("$name must look like https://name.example")
    return "\"$text\""
}

// The release key lives outside the repository (see README). Without it the release APK stays unsigned.
val keyFile = file(providers.gradleProperty("moalejii.keystore").getOrElse(System.getProperty("user.home") + "/Moalejii-keys/keystore.properties"))
val releaseKey = if (keyFile.exists()) Properties().apply { keyFile.inputStream().use(::load) } else null

// Debug builds only: trust the certificates a tester installs on the phone and, with -Pmoalejii.testCa=<ca.pem>, a local test server's.
val debugRes = layout.buildDirectory.dir("generated/debugTrust").get().asFile.also { res ->
    res.deleteRecursively()
    val testCa = providers.gradleProperty("moalejii.testCa").orNull?.let(::file)
    testCa?.copyTo(File(res, "raw/test_ca.pem"))
    File(res, "xml").mkdirs()
    File(res, "xml/network_security_config.xml").writeText("""<?xml version="1.0" encoding="utf-8"?>
<network-security-config>
    <base-config cleartextTrafficPermitted="false"><trust-anchors><certificates src="system" /></trust-anchors></base-config>
    <debug-overrides><trust-anchors><certificates src="user" />${if (testCa == null) "" else "<certificates src=\"@raw/test_ca\" />"}</trust-anchors></debug-overrides>
</network-security-config>
""")
}

android {
    namespace = "com.kneerehab.phone"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.kneerehab.phone"
        minSdk = 26
        targetSdk = 36
        versionCode = 2
        versionName = "2.0"
        ndk { abiFilters += "arm64-v8a" } // every phone of the last years; other kinds would only make the file bigger
        buildConfigField("String", "MOALEJII_URL", address("moalejii.url"))
        buildConfigField("String", "KNEE_URL", address("knee.url"))
    }
    buildFeatures.buildConfig = true
    releaseKey?.let { key ->
        signingConfigs.create("release") {
            storeFile = File(keyFile.parentFile, key.getProperty("storeFile"))
            storePassword = key.getProperty("storePassword")
            keyAlias = key.getProperty("keyAlias")
            keyPassword = key.getProperty("keyPassword")
        }
    }
    buildTypes.getByName("release") { signingConfig = signingConfigs.findByName("release") }
    sourceSets.getByName("debug").res.srcDir(debugRes)
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    testOptions.unitTests {
        isIncludeAndroidResources = true
        all { it.maxHeapSize = "1200m" } // one process: several fight over Robolectric's lock file
    }
}

val modelFiles = listOf("find.onnx", "pose_fine.onnx", "pose_fast.onnx")
tasks.named("preBuild") {
    val assets = file("src/main/assets")
    doFirst {
        val missing = modelFiles.filterNot { File(assets, it).exists() }
        if (missing.isNotEmpty()) throw GradleException("Missing model files $missing: run get-models.ps1 first")
    }
}

dependencies {
    implementation("androidx.activity:activity:1.11.0")
    implementation("androidx.camera:camera-camera2:1.5.1")
    implementation("androidx.camera:camera-lifecycle:1.5.1")
    implementation("androidx.work:work-runtime:2.11.1")
    implementation("com.microsoft.onnxruntime:onnxruntime-android:1.31.1")

    testImplementation("junit:junit:4.13.2")
    testImplementation("org.robolectric:robolectric:4.16")
    testImplementation("androidx.test:core:1.7.0")
    testImplementation("androidx.work:work-testing:2.11.1")
    testImplementation("com.squareup.okhttp3:mockwebserver:4.12.0")
    testImplementation("com.squareup.okhttp3:okhttp-tls:4.12.0")
}

// The tests run on the PC, so they need the PC build of the same model runtime.
configurations.matching { it.name.endsWith("UnitTestRuntimeClasspath") }.configureEach {
    resolutionStrategy.dependencySubstitution {
        substitute(module("com.microsoft.onnxruntime:onnxruntime-android"))
            .using(module("com.microsoft.onnxruntime:onnxruntime:1.31.1"))
    }
}

// On Windows, Android Studio's Java carries an old C++ runtime that crashes the PC model runtime. The tests run on a
// copy without it, so they get the up-to-date one from Windows. The phone is not affected.
if (System.getProperty("os.name").startsWith("Windows")) {
    tasks.withType<Test>().configureEach {
        val java = layout.buildDirectory.file("test-java/bin/java.exe").get().asFile
        if (!java.exists()) copy { // Gradle wants the file there before any task runs
            from(System.getProperty("java.home")) {
                exclude("bin/msvcp140*.dll", "bin/vcruntime140*.dll", "jmods/**", "lib/src.zip")
            }
            into(java.parentFile.parentFile)
        }
        executable = java.path
    }
}
