<a id="topic-1"></a>

# Android-Änderungen testen

<!-- doc-languages -->
[简体中文](../../../android/testing.md) · [繁體中文](../../zh-TW/android/testing.md) · [English](../../en/android/testing.md) · [日本語](../../ja/android/testing.md) · [한국어](../../ko/android/testing.md) · [Español](../../es/android/testing.md) · [Français](../../fr/android/testing.md) · **Deutsch**
<!-- /doc-languages -->

Erstelle zuerst gemäß der [Build-Anleitung](../../../../README.de.md) die NativeAOT-Bibliothek von HarnessCore für Android arm64. Kompiliere anschließend die App und die Instrumentierungstests mit Gradle. Die App lädt die Bibliothek beim Start über JNI. Wenn du nur das APK neu erstellst, verwendet es weiterhin die zuletzt erstellte Kernbibliothek.

Compose-UI-Tests prüfen die Navigation, Rückkehranimationen, das Wechseln von Chats innerhalb eines Raums und das Bearbeiten. Für Netzwerkabläufe liefert MockWebServer reproduzierbare Modellereignisse. Tests können eine Modellanfrage anhalten, um die Reaktionsfähigkeit der Oberfläche zu prüfen. HarnessCore-Tests decken zudem das Zusammenspiel von Plugins und Zustand von Anfang bis Ende ab.

Beim APK-Build wird geprüft, ob die initrd des Container-Images das aktuelle Startskript des Gasts enthält. `ContainerPortabilityTest` startet auf einem echten Gerät den Chat- und den Vorlagencontainer. Mit `shell` des Agenten prüft der Test, ob beide Arbeitslaufwerke gleichzeitig nutzbar sind und ihre Dateien getrennt behalten.

`NativeMediaToolsTest` verwendet die im APK enthaltene FFmpeg-Laufzeit. Der Test codiert Asset-Eingaben des Agenten als H.264, prüft mit `ffprobe` Codec und Auflösung und ruft beide Werkzeuge auch aus einem per Plugin erzeugten TemporaryAgent auf.

Installiere bei gewöhnlichen Gerätetests über die bestehende App, um Gespräche und Einstellungen zu erhalten. Erstelle für einen Erststarttest mit dem Gradle-Argument `-Pminirp.isolatedTest=true` eine Variante mit eigener Anwendungs-ID. So lassen sich leere Datenbestände, das Erstellen von Vorlagen und Plugin-Einstiege prüfen, ohne die reguläre Installation zurückzusetzen.

`BackgroundTurnsTest` prüft die erstmalige Freigabe für Hintergrundantworten in einer frischen Testinstallation. MockWebServer hält eine Antwort an. Der Test wechselt zum Startbildschirm, gibt die Antwort frei und prüft den Abschluss, das Entfernen der Benachrichtigung und den Chat nach dem erneuten Öffnen. Ein manueller Abbruch und ein simulierter Fehler prüfen zudem den Unterbrechungshinweis. Ab Android 16 prüft der Test die von der App angeforderten Live Updates. Ob das System die Benachrichtigung hervorhebt, hängt von Gerät und Nutzereinstellungen ab.

`LiveUpdatesDeviceProbe` prüft die Statusleiste auf einem echten Gerät. Installiere die mit `-Pminirp.isolatedTest=true` erstellte App und das Test-APK im Benutzerkonto des Geräteeigentümers und starte die Prüfung mit dem folgenden Befehl.

```sh
adb shell am instrument --user 0 -w -r -e inspectLiveUpdates true -e class 'com.minirp.app.LiveUpdatesDeviceProbe#observeBackgroundTurn' com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

Erlaube der isolierten Test-App beim ersten Start auf dem Gerät Benachrichtigungen. Anhand einer lokalen Modellantwort prüft der Test, dass die Antwort nach dem Wechsel zum Startbildschirm fertig wird und die Benachrichtigung verschwindet. Er meldet, ob das System die Hervorhebung erlaubt, die Anfrage die Kriterien erfüllt und die Benachrichtigung hervorgehoben wurde. Mit erteilter Berechtigung kannst du denselben Ablauf unter verschiedenen Systemeinstellungen wiederholen.

Auf dem getesteten Gerät mit ColorOS 17 öffnet MiniRP unter Einstellungen → Hintergrundantworten → Live-Updates die Benachrichtigungseinstellungen der App. Ist dort die Anzeige von Live-Aktivitäten in der Fluid Cloud aktiviert, erscheint die laufende Antwort auf dem Startbildschirm in der Fluid Cloud. Auf dem Testgerät war dieser Schalter anfangs aus. Hintergrundantworten werden auch bei ausgeschaltetem Schalter abgeschlossen.
