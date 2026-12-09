import groovy.json.JsonSlurper
import javax.inject.Inject
import java.io.DataInputStream
import java.nio.file.Files
import java.util.zip.GZIPInputStream

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.plugin.compose")
    id("org.jetbrains.kotlin.plugin.serialization")
}

val openUiSource = rootProject.layout.projectDirectory.dir("genui")
val managedStage = providers.environmentVariable("MINIRP_MANAGED_BUILD_STAGE").orNull?.let(::file)
if (managedStage != null) layout.buildDirectory.set(managedStage.resolve("android"))

abstract class CheckBuildStorage : DefaultTask() {
    @get:Input abstract val directories: MapProperty<String, String>
    @get:Input abstract val requiredMiB: MapProperty<String, Long>

    @TaskAction
    fun checkVolumes() {
        val volumes = directories.get().entries.groupBy { (_, path) ->
            val directory = generateSequence(File(path).canonicalFile) { it.parentFile }
                .first(File::isDirectory)
            Files.getFileStore(directory.toPath())
        }
        val required = requiredMiB.get()
        volumes.forEach { (volume, entries) ->
            val minimum = (1024 + entries.sumOf { required.getValue(it.key) }) * 1024 * 1024
            val available = volume.usableSpace
            check(available >= minimum) {
                val locations = entries.joinToString { (label, path) -> "$label: $path" }
                "Insufficient disk space before Android build. $locations. " +
                    "${available / (1024 * 1024)} MiB free, ${minimum / (1024 * 1024)} MiB required."
            }
        }
    }
}

if (managedStage == null) {
    val gradleCache = gradle.gradleUserHomeDir
    val compilerTemp = System.getProperty("java.io.tmpdir")
    val checkBuildStorage by tasks.registering(CheckBuildStorage::class) {
        directories.put("Android build outputs", layout.buildDirectory.map { it.asFile.absolutePath })
        directories.put("Gradle cache", gradleCache.absolutePath)
        directories.put("compiler temporary files", compilerTemp)
        requiredMiB.putAll(mapOf("Android build outputs" to 4096L, "Gradle cache" to 2560L, "compiler temporary files" to 1024L))
    }
    tasks.named("preBuild") { dependsOn(checkBuildStorage) }
}
val optimizeDebug = providers.gradleProperty("minirp.optimizeDebug").orNull == "true"
val containerRuntime = providers.gradleProperty("minirp.containerRuntime").orNull?.let(::file)
    ?: file("../../../artifacts/container-runtime/android").takeIf { it.isDirectory }
val containerImage = providers.gradleProperty("minirp.containerImage").orNull?.let(::file)
    ?: file("../../../artifacts/container-image").takeIf { it.resolve("SHA256SUMS").isFile }
val curlRuntime = providers.gradleProperty("minirp.curlRuntime").orNull?.let(::file)
    ?: file("../../../artifacts/curl-runtime/android").takeIf { it.isDirectory }
val ffmpegRuntime = providers.gradleProperty("minirp.ffmpegRuntime").orNull?.let(::file)
    ?: file("../../../artifacts/ffmpeg-complete-runtime/android").takeIf { it.isDirectory }
abstract class StageContainerImage : Sync() {
    @get:OutputDirectory abstract val outputDirectory: DirectoryProperty
    @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val guestInit: RegularFileProperty
    @get:Optional @get:InputFile @get:PathSensitive(PathSensitivity.NONE) abstract val guestInitrd: RegularFileProperty

    init {
        into(outputDirectory)
        doFirst {
            guestInitrd.asFile.orNull?.let { verifyGuestInit(it, guestInit.get().asFile.readBytes()) }
        }
    }

    // The image checksum alone accepts a previously built initrd with outdated guest startup code.
    private fun verifyGuestInit(initrd: File, expected: ByteArray) {
        DataInputStream(GZIPInputStream(initrd.inputStream().buffered())).use { archive ->
            val header = ByteArray(110)
            while (true) {
                archive.readFully(header)
                check(header.decodeToString(0, 6) == "070701") { "Invalid container initrd archive." }
                val size = header.decodeToString(54, 62).toLong(16)
                val nameSize = header.decodeToString(94, 102).toInt(16)
                check(nameSize in 1..4096) { "Invalid container initrd entry name." }
                val name = ByteArray(nameSize).also(archive::readFully).decodeToString(0, nameSize - 1)
                archive.skipNBytes(((4 - (110 + nameSize) % 4) % 4).toLong())
                if (name == "TRAILER!!!") break
                if (name.removePrefix("./") == "init") {
                    check(size == expected.size.toLong() && archive.readNBytes(expected.size).contentEquals(expected)) {
                        "The container initrd is outdated. Rebuild the image with eng/container/build-image.sh."
                    }
                    return
                }
                archive.skipNBytes((size + 3) / 4 * 4)
            }
        }
        error("The container initrd is missing its guest startup script.")
    }
}

val stageContainerImage by tasks.registering(StageContainerImage::class) {
    outputDirectory.set(layout.buildDirectory.dir("generated/container/assets"))
    guestInit.set(rootProject.layout.projectDirectory.file("../../eng/container/init"))
    if (containerImage != null) {
        check(containerImage.resolve("HOST_FFMPEG").isFile) { "Rebuild the Alpine image without FFmpeg." }
        guestInitrd.set(containerImage.resolve("initrd.gz"))
        from(containerImage) {
            into("container-image")
            include("kernel", "initrd.gz", "root.squashfs", "SHA256SUMS", "MICROVM", "ROOM_VM")
            rename("initrd.gz", "initrd.img")
        }
    }
    if (curlRuntime != null) from(curlRuntime) {
        into("licenses")
        include("*-license.txt")
    }
    if (ffmpegRuntime != null) from(ffmpegRuntime) {
        into("licenses")
        include("ffmpeg-license.txt", "ffmpeg-source.tar.xz")
    }
}
val npm = if (System.getProperty("os.name").startsWith("Windows"))
    listOf("cmd.exe", "/d", "/c", "npm.cmd") else listOf("npm")

abstract class BuildOpenUiAssets : DefaultTask() {
    @get:Internal abstract val sourceDirectory: DirectoryProperty
    @get:InputFiles @get:PathSensitive(PathSensitivity.RELATIVE)
    abstract val sourceFiles: ConfigurableFileCollection
    @get:OutputDirectory abstract val outputDirectory: DirectoryProperty
    @get:Inject abstract val execOperations: ExecOperations
    @get:Inject abstract val fileSystemOperations: FileSystemOperations

    @TaskAction
    fun bundle() {
        val destination = outputDirectory.get()
        fileSystemOperations.delete { delete(destination.dir("openui")) }
        execOperations.exec {
            workingDir(sourceDirectory.get().asFile)
            commandLine("node", "build.mjs", destination.asFile.absolutePath)
        }
    }
}

val installOpenUiDependencies by tasks.registering(Exec::class) {
    workingDir(openUiSource.asFile)
    inputs.files(openUiSource.file("package.json"), openUiSource.file("package-lock.json"))
    outputs.file(openUiSource.file("node_modules/.package-lock.json"))
    commandLine(npm + listOf("ci", "--ignore-scripts", "--no-audit", "--no-fund"))
}

val buildOpenUiAssets by tasks.registering(BuildOpenUiAssets::class) {
    dependsOn(installOpenUiDependencies)
    sourceDirectory.set(openUiSource)
    sourceFiles.from(fileTree(openUiSource).matching { exclude("node_modules/**", "dist/**") })
    sourceFiles.from(rootProject.layout.projectDirectory.file("../../sdk/javascript/index.js"))
    outputDirectory.set(layout.buildDirectory.dir("generated/openui/assets"))
}

androidComponents.onVariants { variant ->
    variant.sources.assets?.addGeneratedSourceDirectory(buildOpenUiAssets, BuildOpenUiAssets::outputDirectory)
    if (containerImage != null || curlRuntime != null || ffmpegRuntime != null) {
        variant.sources.assets?.addGeneratedSourceDirectory(stageContainerImage, StageContainerImage::outputDirectory)
    }
}

android {
    namespace = "com.minirp.app"
    compileSdk = 37
    ndkVersion = "28.2.13676358"
    defaultConfig {
        // Android uses the application ID and signing key to preserve installed data on upgrade.
        applicationId = "com.minichat.app"
        manifestPlaceholders["appLabel"] = "@string/app_name"
        minSdk = 26
        targetSdk = 36
        versionCode = 27
        versionName = "1.4.0"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        val symbolSource = JsonSlurper().parse(file("../../../assets/branding/material-symbols-source.json")) as Map<*, *>
        testInstrumentationRunnerArguments["materialSymbols"] = (symbolSource["icons"] as List<*>).joinToString(",")
        ndk { abiFilters += "arm64-v8a" }
        externalNativeBuild { cmake { arguments += "-DANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON" } }
    }
    buildFeatures {
        compose = true
        buildConfig = true
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_21
        targetCompatibility = JavaVersion.VERSION_21
    }
    androidResources {
        generateLocaleConfig = true
        noCompress += "squashfs"
    }
    externalNativeBuild {
        cmake {
            path = file("src/main/cpp/CMakeLists.txt")
            version = "3.22.1"
            if (managedStage != null) buildStagingDirectory = managedStage.resolve("android-native")
        }
    }
    packaging {
        jniLibs {
            // The headless executable must run from the package manager's executable directory.
            useLegacyPackaging = containerRuntime != null || curlRuntime != null || ffmpegRuntime != null
            // Older local builds may still have this generated binary in jniLibs.
            excludes += "**/libminichatcore.so"
        }
        resources { merges += "META-INF/LICENSE.md" }
    }
    if (containerRuntime != null) sourceSets.named("main") {
        jniLibs.srcDir(containerRuntime.resolve("jniLibs"))
        assets.srcDir(containerRuntime.resolve("assets"))
    }
    if (curlRuntime != null) sourceSets.named("main") { jniLibs.srcDir(curlRuntime.resolve("jniLibs")) }
    if (ffmpegRuntime != null) sourceSets.named("main") { jniLibs.srcDir(ffmpegRuntime.resolve("jniLibs")) }
    sourceSets.named("androidTest") { assets.srcDir("../../../tests/fixtures") }
    buildTypes {
        debug {
            if (optimizeDebug) {
                isDebuggable = false
                isMinifyEnabled = true
                isShrinkResources = true
                proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            }
            val isolatedTest =
                providers.gradleProperty("minirp.isolatedTest")
                    .orElse(providers.gradleProperty("minichat.isolatedTest"))
            if (isolatedTest.orNull == "true") {
                applicationIdSuffix = ".qa"
                manifestPlaceholders["appLabel"] = "@string/app_name_beta"
            }
        }
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
        }
    }
}

tasks.matching { it.name == "preReleaseBuild" }.configureEach {
    doFirst {
        check(containerImage?.resolve("SHA256SUMS")?.isFile == true &&
            containerImage?.resolve("ROOM_VM")?.isFile == true &&
            containerRuntime?.resolve("jniLibs/arm64-v8a/libminirp_qemu.so")?.isFile == true) {
            "Release builds require the bundled x86-64 Alpine image and Android QEMU runtime."
        }
        check(curlRuntime?.resolve("jniLibs/arm64-v8a/libminirp_curl.so")?.isFile == true) {
            "Release builds require the native curl runtime."
        }
        check(ffmpegRuntime != null && listOf("ffmpeg", "ffprobe").all {
            ffmpegRuntime.resolve("jniLibs/arm64-v8a/libminirp_$it.so").isFile
        } && ffmpegRuntime.resolve("ffmpeg-source.tar.xz").isFile && ffmpegRuntime.resolve("ffmpeg-license.txt").isFile &&
            ffmpegRuntime.resolve("LIBX264").isFile) {
            "Release builds require the shared FFmpeg runtime with libx264 and corresponding source."
        }
    }
}

dependencies {
    val composeBom = platform("androidx.compose:compose-bom:2026.08.00")
    implementation(composeBom)
    implementation("androidx.activity:activity-compose:1.13.0")
    implementation("androidx.appcompat:appcompat:1.7.1")
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.material3:material3:1.5.0-rc01")
    implementation("androidx.lifecycle:lifecycle-viewmodel-compose:2.10.0")
    implementation("androidx.lifecycle:lifecycle-runtime-compose:2.10.0")
    implementation("androidx.datastore:datastore-preferences:1.3.0")
    implementation("androidx.webkit:webkit:1.15.0")
    implementation("com.squareup.okhttp3:okhttp:5.3.2")
    implementation("com.mikepenz:multiplatform-markdown-renderer-m3:0.43.0")
    implementation("io.github.huarangmeng:latex-renderer:1.6.3")
    implementation("io.github.huarangmeng:latex-fonts-katex:1.6.3")
    implementation("androidx.paging:paging-compose:3.5.3")
    implementation("androidx.media3:media3-transformer:1.11.1")
    implementation("androidx.media3:media3-exoplayer:1.11.1")
    implementation("androidx.media3:media3-ui:1.11.1")
    implementation("androidx.media3:media3-ui-compose:1.11.1")
    implementation("me.saket.telephoto:zoomable-image-coil3:0.19.0")
    implementation("com.materialkolor:material-kolor:5.0.1")
    implementation("androidx.navigation:navigation-compose:2.10.1")
    implementation("androidx.concurrent:concurrent-futures:1.2.0")
    implementation("com.caoccao.javet:javet-v8-android:6.0.3")
    implementation("org.bouncycastle:bcpkix-jdk18on:1.87")
    debugImplementation("androidx.compose.ui:ui-tooling")
    debugImplementation("androidx.compose.ui:ui-test-manifest")
    androidTestImplementation(composeBom)
    androidTestImplementation("androidx.compose.ui:ui-test-junit4")
    androidTestImplementation("androidx.test:runner:1.7.0")
    androidTestImplementation("androidx.test.ext:junit:1.3.0")
    androidTestImplementation("com.squareup.okhttp3:mockwebserver3:5.3.2")
}
