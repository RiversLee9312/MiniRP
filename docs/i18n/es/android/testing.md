<a id="topic-1"></a>

# Verificar cambios en Android

<!-- doc-languages -->
[简体中文](../../../android/testing.md) · [繁體中文](../../zh-TW/android/testing.md) · [English](../../en/android/testing.md) · [日本語](../../ja/android/testing.md) · [한국어](../../ko/android/testing.md) · **Español** · [Français](../../fr/android/testing.md) · [Deutsch](../../de/android/testing.md)
<!-- /doc-languages -->

Siga las [instrucciones de compilación](../../../../README.es.md) para generar la biblioteca NativeAOT HarnessCore para Android arm64. Después compile la aplicación y las pruebas de instrumentación con Gradle. La aplicación carga la biblioteca mediante JNI al iniciarse. Si solo vuelve a generar el APK, se reutiliza la última biblioteca compilada.

Las pruebas de Compose UI comprueban la navegación, la animación de retroceso, el cambio de Chat dentro de un Room y la edición. MockWebServer proporciona eventos de modelo deterministas y permite suspender una solicitud para comprobar que la interfaz sigue respondiendo. Las pruebas de HarnessCore también cubren de extremo a extremo los complementos y el estado.

Al compilar el APK se comprueba que el initrd de la imagen del contenedor incluye el script de arranque actual del invitado. `ContainerPortabilityTest` inicia los contenedores del chat y del escenario en un dispositivo físico y usa `shell` del agente para comprobar que ambos discos de trabajo pueden usarse al mismo tiempo y conservar sus respectivos archivos.

`NativeMediaToolsTest` usa el entorno FFmpeg incluido en el APK. La prueba codifica H.264 desde una entrada Asset del agente, comprueba el códec y la resolución con `ffprobe`, y ejecuta ambas herramientas desde un TemporaryAgent creado por un complemento.

En las verificaciones normales, instale la actualización sobre la aplicación existente para conservar conversaciones y ajustes. Para probar el primer inicio, la opción de Gradle `-Pminirp.isolatedTest=true` genera una versión con otro applicationId. Así puede comprobar el inicio con datos vacíos, la creación de escenarios y el acceso a los complementos sin borrar su aplicación habitual.

`BackgroundTurnsTest` comprueba la primera autorización de respuestas en segundo plano en una instalación de prueba limpia. MockWebServer pausa una respuesta y la libera al volver a la pantalla de inicio del teléfono. Se comprueba que la respuesta termina, que la notificación se retira y que el chat conserva el contenido al abrirlo otra vez. Una detención manual y un fallo simulado verifican los avisos de interrupción. Desde Android 16 se comprueba la solicitud de Live Updates de la aplicación; la promoción de la notificación depende del sistema y de los ajustes del usuario.

`LiveUpdatesDeviceProbe` permite comprobar la barra de estado en un dispositivo físico. En el perfil del propietario, instale la aplicación y el APK de pruebas compilados con `-Pminirp.isolatedTest=true` y ejecute la sonda con el siguiente comando.

```sh
adb shell am instrument --user 0 -w -r -e inspectLiveUpdates true -e class 'com.minirp.app.LiveUpdatesDeviceProbe#observeBackgroundTurn' com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

En el primer inicio, permita que la versión de prueba aislada envíe notificaciones. Una respuesta de modelo local permite verificar que, en la pantalla de inicio, la generación termina y la notificación desaparece. La prueba también indica si el sistema lo permite, si la solicitud es válida y si la notificación se ha promovido. Con las notificaciones activadas, repita la secuencia para comparar ajustes del sistema.

En ColorOS 17, «Ajustes → Respuestas en segundo plano → Actualizaciones en directo» abre los ajustes de notificaciones de MiniRP. Al activar allí las actividades en directo en Fluid Cloud, la respuesta en curso aparece en Fluid Cloud en la pantalla de inicio. La opción estaba desactivada inicialmente en el dispositivo probado; aun así, la respuesta podía completarse en segundo plano.

## Historial de conversaciones largas

Ejecuta `TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader` con la cuenta propietaria del dispositivo. Desplázate rápidamente al inicio dos veces. Comprueba que cada vez se solicite solo la página anterior correspondiente y que el primer mensaje visible conserve su clave tras la inserción. Usa `TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader` para verificar que un historial local largo se abra por el último mensaje.

```sh
adb shell am instrument --user 0 -w -e class com.minirp.app.TraceInteractionTest#remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader,com.minirp.app.TraceInteractionTest#longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```

Compila ambos APK optimizados desde `apps/android`. Solo la compilación de perfilado conserva las interfaces de las pruebas. Instala primero la aplicación y después el APK de prueba con `adb install -r --user 0`. En Android 12 o posterior, mide la apertura en frío tras la migración con 3000 mensajes simulados. Compara por separado la llegada de la primera página, el envío del fotograma con el último mensaje (`contentFrameMs`) y su aparición en el árbol de accesibilidad (`reachedMs`).

```sh
./gradlew -Pminirp.optimizeDebug=true -Pminirp.profileTests=true :app:assembleDebug :app:assembleDebugAndroidTest
adb install -r --user 0 app/build/outputs/apk/debug/app-debug.apk
adb install -r --user 0 app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
adb shell am instrument --user 0 -w -e profileLongChat true -e coldLibrary true -e class 'com.minirp.app.PresetFrameTimingTest#profileLongChat' com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner
```
