import groovy.json.JsonSlurper
import com.android.build.api.artifact.ScopedArtifact
import com.android.build.api.variant.ScopedArtifacts
import javax.inject.Inject
import java.nio.file.Files
import java.security.MessageDigest
import java.security.DigestInputStream
import java.io.OutputStream
import java.io.InputStream
import java.util.zip.GZIPInputStream
import java.util.HexFormat
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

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
    val checkBuildStorage = tasks.register<CheckBuildStorage>("checkBuildStorage") {
        directories.put("Android build outputs", layout.buildDirectory.map { it.asFile.absolutePath })
        directories.put("Gradle cache", gradleCache.absolutePath)
        directories.put("compiler temporary files", compilerTemp)
        requiredMiB.putAll(mapOf("Android build outputs" to 4096L, "Gradle cache" to 2560L, "compiler temporary files" to 1024L))
    }
    tasks.named("preBuild") { dependsOn(checkBuildStorage) }
}
val optimizeDebug = providers.gradleProperty("minirp.optimizeDebug").orNull == "true"
val prootRuntime = providers.gradleProperty("minirp.prootRuntime").orNull?.takeIf { it.isNotBlank() }?.let(::file)
    ?: file("../../../artifacts/proot-runtime/android").takeIf { it.resolve("ARM64_PROOT").isFile }
val layerfsRuntime = providers.gradleProperty("minirp.layerfsRuntime").orNull?.takeIf { it.isNotBlank() }?.let(::file)
    ?: file("../../../artifacts/layerfs-runtime/android-package").takeIf { it.resolve("ARM64_LAYERFS").isFile }
require(prootRuntime == null || prootRuntime.resolve("ARM64_PROOT").isFile) {
    "Use the verified Android ARM64 PRoot runtime."
}
require(layerfsRuntime == null || layerfsRuntime.resolve("ARM64_LAYERFS").isFile) {
    "Use the verified Android ARM64 LayerFS runtime."
}
val prootProbeRuntime = providers.gradleProperty("minirp.prootProbeRuntime").orNull?.takeIf { it.isNotBlank() }?.let(::file)
require(prootProbeRuntime == null || providers.gradleProperty("minirp.isolatedTest").orNull == "true") {
    "The PRoot capability probe is only available in the isolated QA build."
}
if (prootRuntime != null) {
    val verifyProotRuntime = tasks.register("verifyProotRuntime") {
        val runtime = prootRuntime
        inputs.dir(runtime)
        inputs.file(rootProject.file("../../eng/container/guest.py"))
        inputs.file(rootProject.file("../../eng/container/proot/worker.py"))
        doLast {
            fun hash(input: InputStream): String {
                val digest = MessageDigest.getInstance("SHA-256")
                DigestInputStream(input, digest).use { it.transferTo(OutputStream.nullOutputStream()) }
                return HexFormat.of().formatHex(digest.digest())
            }
            fun hash(file: File) = hash(file.inputStream())
            fun readManifest(file: File): Map<String, String> {
                val entries = linkedMapOf<String, String>()
                file.readLines().filter { it.isNotBlank() }.forEach { line ->
                    val fields = line.split(Regex("\\s+"), limit = 2)
                    check(fields.size == 2 && fields[0].matches(Regex("[a-f0-9]{64}")) &&
                        entries.put(fields[1], fields[0]) == null) { "Invalid PRoot runtime checksum." }
                }
                return entries
            }
            val entries = readManifest(runtime.resolve("SHA256SUMS"))
            val native = "jniLibs/arm64-v8a/"
            val requiredLibraries = setOf("libminirp_proot.so", "libminirp_proot_exec.so", "libminirp_proot_loader.so",
                "libtalloc.so", "libandroid-shmem.so")
                .map { native + it }.toSet()
            val requiredAssets = setOf("assets/proot/rootfs.tar.gz", "assets/proot/image.sha256", "assets/proot/rootfs.sha256")
            val required = requiredLibraries + requiredAssets + setOf("ROOTFS.SHA256", "WORKER.SHA256")
            check(entries.keys.containsAll(required)) { "Incomplete Android PRoot runtime." }
            val stagedLibraries = runtime.resolve("jniLibs").walkTopDown().filter { it.isFile }
                .map { it.relativeTo(runtime).invariantSeparatorsPath }.toSet()
            val stagedAssets = runtime.resolve("assets").walkTopDown().filter { it.isFile }
                .map { it.relativeTo(runtime).invariantSeparatorsPath }.toSet()
            check(stagedLibraries == requiredLibraries &&
                stagedAssets.filterNot { it.startsWith("assets/licenses/") }.toSet() == requiredAssets &&
                entries.keys == stagedLibraries + stagedAssets + setOf("ROOTFS.SHA256", "WORKER.SHA256")) {
                "Unexpected Android PRoot runtime files."
            }
            entries.forEach { (name, expected) ->
                val path = runtime.resolve(name).canonicalFile
                check(path.toPath().startsWith(runtime.canonicalFile.toPath()) && path.isFile && hash(path) == expected) {
                    "PRoot runtime checksum mismatch."
                }
            }
            val imageHashes = readManifest(runtime.resolve("assets/proot/image.sha256"))
            val rootHashes = readManifest(runtime.resolve("ROOTFS.SHA256"))
            check(imageHashes.keys == setOf("kernel", "initrd.img", "root.squashfs") &&
                rootHashes.keys == setOf("root.squashfs") && rootHashes["root.squashfs"] == imageHashes["root.squashfs"]) {
                "PRoot root image provenance is invalid."
            }
            val archiveHashes = readManifest(runtime.resolve("assets/proot/rootfs.sha256"))
            check(archiveHashes.keys == setOf("rootfs.tar") &&
                archiveHashes["rootfs.tar"] == hash(GZIPInputStream(runtime.resolve("assets/proot/rootfs.tar.gz").inputStream()))) {
                "PRoot root filesystem checksum mismatch."
            }
            val workerHashes = readManifest(runtime.resolve("WORKER.SHA256"))
            check(workerHashes == mapOf("guest.py" to hash(rootProject.file("../../eng/container/guest.py")),
                "worker.py" to hash(rootProject.file("../../eng/container/proot/worker.py")))) {
                "Rebuild PRoot with current guest scripts."
            }
        }
    }
    tasks.named("preBuild") { dependsOn(verifyProotRuntime) }
}
if (layerfsRuntime != null) {
    val verifyLayerfsRuntime = tasks.register("verifyLayerfsRuntime") {
        val runtime = layerfsRuntime
        inputs.dir(runtime)
        doLast {
            val entries = linkedMapOf<String, String>()
            runtime.resolve("SHA256SUMS").readLines().filter { it.isNotBlank() }.forEach { line ->
                val fields = line.split(Regex("\\s+"), limit = 2)
                check(fields.size == 2 && fields[0].matches(Regex("[a-f0-9]{64}")) &&
                    entries.put(fields[1], fields[0]) == null) { "Invalid LayerFS runtime checksum." }
            }
            val native = "jniLibs/arm64-v8a/"
            val requiredLibraries = setOf(native + "libminirp_layerfs.so", native + "libminirp_layerfs_legacy.so")
            val libraries = runtime.resolve("jniLibs").walkTopDown().filter { it.isFile }
                .map { it.relativeTo(runtime).invariantSeparatorsPath }.toSet()
            val licenses = runtime.resolve("assets").walkTopDown().filter { it.isFile }
                .map { it.relativeTo(runtime).invariantSeparatorsPath }.toSet()
            check(libraries == requiredLibraries && licenses.isNotEmpty() &&
                licenses.all { it.startsWith("assets/licenses/") } && entries.keys == libraries + licenses) {
                "Unexpected or incomplete Android LayerFS runtime files."
            }
            entries.forEach { (name, expected) ->
                val path = runtime.resolve(name).canonicalFile
                val digest = MessageDigest.getInstance("SHA-256")
                check(path.toPath().startsWith(runtime.canonicalFile.toPath()) && path.isFile)
                DigestInputStream(path.inputStream(), digest).use { it.transferTo(OutputStream.nullOutputStream()) }
                check(HexFormat.of().formatHex(digest.digest()) == expected) { "LayerFS runtime checksum mismatch." }
            }
        }
    }
    tasks.named("preBuild") { dependsOn(verifyLayerfsRuntime) }
}
val curlRuntime = providers.gradleProperty("minirp.curlRuntime").orNull?.let(::file)
    ?: file("../../../artifacts/curl-runtime/android").takeIf { it.isDirectory }
val ffmpegRuntime = providers.gradleProperty("minirp.ffmpegRuntime").orNull?.let(::file)
    ?: file("../../../artifacts/ffmpeg-complete-runtime/android").takeIf { it.isDirectory }
val ffmpegSourceArchive = ffmpegRuntime?.let { runtime ->
    listOf("ffmpeg-source.zip", "ffmpeg-source.tar.xz").map { runtime.resolve(it) }.firstOrNull { it.isFile }
}

abstract class StageNativeLicenses : Sync() {
    @get:OutputDirectory abstract val outputDirectory: DirectoryProperty
    @get:Optional @get:InputFile @get:PathSensitive(PathSensitivity.NAME_ONLY) abstract val ffmpegSource: RegularFileProperty

    init {
        into(outputDirectory)
        doLast {
            ffmpegSource.asFile.orNull?.let { source ->
                val digest = MessageDigest.getInstance("SHA-256")
                DigestInputStream(source.inputStream(), digest).use { it.transferTo(OutputStream.nullOutputStream()) }
                val hash = HexFormat.of().formatHex(digest.digest())
                val attachment = if (source.extension == "zip") source.name else "ffmpeg-source-android.tar.xz"
                outputDirectory.file("licenses/ffmpeg-source.sha256").get().asFile
                    .writeText("$hash  $attachment\n")
            }
        }
    }
}

val stageNativeLicenses = tasks.register<StageNativeLicenses>("stageNativeLicenses") {
    outputDirectory.set(layout.buildDirectory.dir("generated/native-licenses/assets"))
    if (curlRuntime != null) from(curlRuntime) {
        into("licenses")
        include("*-license.txt")
    }
    if (ffmpegRuntime != null) {
        ffmpegSourceArchive?.let { ffmpegSource.set(it) }
        from(ffmpegRuntime) {
            into("licenses")
            include("ffmpeg-license.txt")
        }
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

val installOpenUiDependencies = tasks.register<Exec>("installOpenUiDependencies") {
    workingDir(openUiSource.asFile)
    inputs.files(openUiSource.file("package.json"), openUiSource.file("package-lock.json"))
    outputs.file(openUiSource.file("node_modules/.package-lock.json"))
    commandLine(npm + listOf("ci", "--ignore-scripts", "--no-audit", "--no-fund"))
}

val buildOpenUiAssets = tasks.register<BuildOpenUiAssets>("buildOpenUiAssets") {
    dependsOn(installOpenUiDependencies)
    sourceDirectory.set(openUiSource)
    sourceFiles.from(fileTree(openUiSource).matching { exclude("node_modules/**", "dist/**") })
    sourceFiles.from(rootProject.layout.projectDirectory.file("../../sdk/javascript/index.js"))
    outputDirectory.set(layout.buildDirectory.dir("generated/openui/assets"))
}

val buildTestLibraries = tasks.register<Exec>("buildTestLibraries") {
    workingDir(rootProject.layout.projectDirectory.dir("../..").asFile)
    commandLine("dotnet", "run", "--project", "src/MiniRP.Core", "-p:LibrarySourceTool=true",
        "--artifacts-path", "artifacts/android-test-library-tool", "--", "build", ".")
}
tasks.matching { it.name.endsWith("AndroidTestAssets") && it.name.startsWith("merge") }.configureEach {
    dependsOn(buildTestLibraries)
}

// The instrumentation APK and target are shrunk separately. Keep only the ABI
// actually referenced by instrumentation, never these extra roots in release.
abstract class TraceTestApi : DefaultTask() {
    @get:Classpath abstract val appJars: ListProperty<RegularFile>
    @get:Classpath abstract val appDirs: ListProperty<Directory>
    @get:Classpath abstract val testJars: ListProperty<RegularFile>
    @get:Classpath abstract val testDirs: ListProperty<Directory>
    @get:Classpath abstract val boot: ListProperty<RegularFile>
    @get:Classpath abstract val d8: RegularFileProperty
    @get:OutputFile abstract val rules: RegularFileProperty
    @get:Inject abstract val exec: ExecOperations

    @TaskAction fun generate() {
        val targets = (appJars.get() + appDirs.get()).map { it.asFile }.filter { it.exists() }.toSet()
        val sources = (testJars.get() + testDirs.get()).map { it.asFile }.filter { it.exists() } - targets
        val argsFile = temporaryDir.resolve("args.txt")
        argsFile.printWriter().use { args ->
            var archiveIndex = 0
            fun add(flag: String, file: File) {
                val input = if (file.isDirectory) {
                    // TraceReferences accepts archives but not javac/kotlinc directories.
                    temporaryDir.resolve("classes-${archiveIndex++}.jar").also { jar ->
                        ZipOutputStream(jar.outputStream().buffered()).use { zip ->
                            zip.setLevel(0)
                            file.walkTopDown().filter { it.isFile && it.extension == "class" }.forEach { item ->
                                zip.putNextEntry(ZipEntry(item.relativeTo(file).invariantSeparatorsPath))
                                item.inputStream().use { it.copyTo(zip) }
                                zip.closeEntry()
                            }
                        }
                    }
                } else file
                args.println(flag)
                args.println(input.absolutePath)
            }
            args.println("--keep-rules")
            // Optional Android test dependencies can reference non-SDK classes.
            args.println("--map-diagnostics:MissingDefinitionsDiagnostic\nerror\nwarning")
            boot.get().forEach { add("--lib", it.asFile) }
            targets.forEach { add("--target", it) }
            sources.forEach { add("--source", it) }
            add("--output", rules.get().asFile)
        }
        exec.javaexec {
            classpath(d8.get().asFile)
            mainClass.set("com.android.tools.r8.tracereferences.TraceReferences")
            args("@${argsFile.absolutePath}")
        }
        check(rules.get().asFile.length() > 0) { "No instrumentation references found" }
        // Kotlin multifile facades extend package-private parts. A traced part
        // can stay named while R8 would move its subclass to the root package.
        rules.get().asFile.appendText("\n-keeppackagenames kotlin.**\n")
    }
}

androidComponents.onVariants { variant ->
    if (variant.name == "debug" && optimizeDebug && providers.gradleProperty("minirp.profileTests").orNull == "true") {
        val sdk = androidComponents.sdkComponents
        val tools = android.buildToolsVersion
        val trace = tasks.register<TraceTestApi>("traceTestApi") {
            boot.set(sdk.bootClasspath)
            d8.set(sdk.sdkDirectory.map { it.file("build-tools/$tools/lib/d8.jar") })
            rules.set(layout.buildDirectory.file("generated/profile/tests.pro"))
        }
        variant.artifacts.forScope(ScopedArtifacts.Scope.ALL).use(trace)
            .toGet(ScopedArtifact.CLASSES, TraceTestApi::appJars, TraceTestApi::appDirs)
        checkNotNull(variant.androidTest).artifacts.forScope(ScopedArtifacts.Scope.ALL).use(trace)
            .toGet(ScopedArtifact.CLASSES, TraceTestApi::testJars, TraceTestApi::testDirs)
        variant.proguardFiles.add(trace.flatMap { it.rules })
    }
    variant.sources.assets?.addGeneratedSourceDirectory(buildOpenUiAssets, BuildOpenUiAssets::outputDirectory)
    if (curlRuntime != null || ffmpegRuntime != null) {
        variant.sources.assets?.addGeneratedSourceDirectory(stageNativeLicenses, StageNativeLicenses::outputDirectory)
    }
}

android {
    namespace = "com.minirp.app"
    compileSdk { version = release(37) { minorApiLevel = 2 } }
    ndkVersion = "30.0.16248370"
    providers.environmentVariable("ANDROID_NDK_ROOT").orNull?.let { ndkPath = it }
    defaultConfig {
        // Android uses the application ID and signing key to preserve installed data on upgrade.
        applicationId = "com.minichat.app"
        manifestPlaceholders["appLabel"] = "@string/app_name"
        manifestPlaceholders["prootProbeEnabled"] = (prootProbeRuntime != null).toString()
        minSdk = 26
        targetSdk = 36
        versionCode = 35
        versionName = "1.6.1"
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
            useLegacyPackaging = prootRuntime != null || layerfsRuntime != null || curlRuntime != null || ffmpegRuntime != null
            // These standalone executables and their small dependency closure are
            // already stripped and verified by their respective native builds.
            // Preserve the byte-identical files covered by SHA256SUMS.
            keepDebugSymbols += listOf(
                "**/libminirp_proot.so", "**/libminirp_proot_exec.so", "**/libminirp_proot_loader.so",
                "**/libtalloc.so", "**/libandroid-shmem.so",
                "**/libminirp_layerfs.so", "**/libminirp_layerfs_legacy.so",
            )
            // Older local builds may still have this generated binary in jniLibs.
            excludes += "**/libminichatcore.so"
        }
        resources { merges += "META-INF/LICENSE.md" }
    }
    if (prootRuntime != null) sourceSets.named("main") {
        jniLibs.directories.add(prootRuntime.resolve("jniLibs").absolutePath)
        assets.directories.add(prootRuntime.resolve("assets").absolutePath)
    }
    if (layerfsRuntime != null) sourceSets.named("main") {
        jniLibs.directories.add(layerfsRuntime.resolve("jniLibs").absolutePath)
        assets.directories.add(layerfsRuntime.resolve("assets").absolutePath)
    }
    if (prootProbeRuntime != null) sourceSets.named("debug") {
        jniLibs.directories.add(prootProbeRuntime.resolve("jniLibs").absolutePath)
        assets.directories.add(prootProbeRuntime.resolve("assets").absolutePath)
    }
    if (curlRuntime != null) sourceSets.named("main") { jniLibs.directories.add(curlRuntime.resolve("jniLibs").absolutePath) }
    if (ffmpegRuntime != null) sourceSets.named("main") { jniLibs.directories.add(ffmpegRuntime.resolve("jniLibs").absolutePath) }
    sourceSets.named("androidTest") { assets.directories.add("../../../artifacts/libraries/tests/fixtures") }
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

tasks.matching { it.name == "packageDebug" }.configureEach {
    doFirst {
        check(prootRuntime?.resolve("ARM64_PROOT")?.isFile == true) {
            "Android packages require the verified Android ARM64 PRoot runtime."
        }
        check(layerfsRuntime?.resolve("ARM64_LAYERFS")?.isFile == true) {
            "Android packages require the verified Android ARM64 LayerFS runtime."
        }
    }
}

tasks.matching { it.name == "preReleaseBuild" }.configureEach {
    doFirst {
        check(prootRuntime?.resolve("ARM64_PROOT")?.isFile == true) {
            "Release builds require the verified Android ARM64 PRoot runtime."
        }
        check(layerfsRuntime?.resolve("ARM64_LAYERFS")?.isFile == true) {
            "Release builds require the verified Android ARM64 LayerFS runtime."
        }
        check(curlRuntime?.resolve("jniLibs/arm64-v8a/libminirp_curl.so")?.isFile == true) {
            "Release builds require the native curl runtime."
        }
        check(ffmpegRuntime != null && listOf("ffmpeg", "ffprobe").all {
            ffmpegRuntime.resolve("jniLibs/arm64-v8a/libminirp_$it.so").isFile
        } && ffmpegRuntime.resolve("ffmpeg-source.zip").let { it.isFile && it.length() > 0 } &&
            ffmpegRuntime.resolve("ffmpeg-license.txt").isFile &&
            ffmpegRuntime.resolve("LIBX264").isFile) {
            "Release builds require the shared FFmpeg runtime with libx264 and ffmpeg-source.zip."
        }
    }
}

dependencies {
    val composeBom = platform("androidx.compose:compose-bom:2026.12.00")
    implementation(composeBom)
    implementation("androidx.activity:activity-compose:1.13.0")
    implementation("androidx.appcompat:appcompat:1.8.0")
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.foundation:foundation")
    implementation("androidx.compose.material3:material3:1.5.0")
    implementation("androidx.lifecycle:lifecycle-viewmodel-compose:2.11.1")
    implementation("androidx.lifecycle:lifecycle-runtime-compose:2.11.1")
    implementation("androidx.datastore:datastore-preferences:1.3.0")
    implementation("androidx.webkit:webkit:1.18.0")
    implementation("com.squareup.okhttp3:okhttp:5.5.1")
    implementation("com.mikepenz:multiplatform-markdown-renderer-m3:0.46.0")
    implementation("io.github.huarangmeng:latex-renderer:1.8.1")
    implementation("io.github.huarangmeng:latex-fonts-katex:1.8.1")
    implementation("androidx.paging:paging-compose:3.5.3")
    implementation("androidx.media3:media3-transformer:1.11.1")
    implementation("androidx.media3:media3-exoplayer:1.11.1")
    implementation("androidx.media3:media3-ui:1.11.1")
    implementation("androidx.media3:media3-ui-compose:1.11.1")
    implementation("me.saket.telephoto:zoomable-image-coil3:0.19.0")
    implementation("com.materialkolor:material-kolor:5.0.1")
    implementation("androidx.navigation:navigation-compose:2.10.2")
    implementation("androidx.concurrent:concurrent-futures:1.3.0")
    implementation("com.caoccao.javet:javet-v8-android:6.0.5")
    implementation("org.bouncycastle:bcpkix-jdk18on:1.87")
    debugImplementation("androidx.compose.ui:ui-tooling")
    debugImplementation("androidx.compose.ui:ui-test-manifest")
    testImplementation("junit:junit:4.13.2")
    androidTestImplementation(composeBom)
    androidTestImplementation("androidx.compose.ui:ui-test-junit4")
    androidTestImplementation("androidx.test:runner:1.7.0")
    androidTestImplementation("androidx.test.ext:junit:1.3.0")
    androidTestImplementation("com.squareup.okhttp3:mockwebserver3:5.5.1")
}
