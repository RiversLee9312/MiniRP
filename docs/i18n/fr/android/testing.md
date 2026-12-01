<a id="topic-1"></a>

# Tester les modifications Android

<!-- doc-languages -->
[简体中文](../../../android/testing.md) · [繁體中文](../../zh-TW/android/testing.md) · [English](../../en/android/testing.md) · [日本語](../../ja/android/testing.md) · [한국어](../../ko/android/testing.md) · [Español](../../es/android/testing.md) · **Français** · [Deutsch](../../de/android/testing.md)
<!-- /doc-languages -->

Suivez les [instructions de compilation](../../../../README.fr.md) pour produire la bibliothèque NativeAOT HarnessCore pour Android arm64, puis utilisez Gradle pour compiler l’application et les tests d’instrumentation. L’application charge la bibliothèque par JNI au démarrage. Reconstruire uniquement l’APK réutilise la dernière bibliothèque compilée.

Les tests Compose UI vérifient la navigation, l’animation de retour, le changement de Chat dans un Room et les modifications. MockWebServer fournit des événements de modèle déterministes et permet de suspendre une requête pour vérifier que l’interface reste réactive. Les tests HarnessCore couvrent aussi le comportement des extensions et de l’état de bout en bout.

La compilation de l’APK vérifie que l’initrd de l’image du conteneur contient le script de démarrage invité à jour. `ContainerPortabilityTest` lance les conteneurs du chat et du scénario sur un appareil physique et utilise `shell` de l’agent pour vérifier que les deux disques de travail fonctionnent en parallèle et conservent leurs propres fichiers.

`NativeMediaToolsTest` utilise le moteur FFmpeg livré dans l’APK. Le test encode du H.264 à partir d’un Asset de l’agent, puis vérifie le codec et la résolution avec `ffprobe`. Il exécute aussi chacun des deux outils depuis un TemporaryAgent créé par une extension.

Pour les vérifications ordinaires, installez la mise à jour par-dessus l’application afin de conserver les conversations et réglages. Pour tester un premier lancement, l’option Gradle `-Pminirp.isolatedTest=true` produit une version avec un applicationId distinct. Vous pouvez ainsi vérifier le démarrage sans données, la création de scénarios et l’accès aux extensions sans effacer l’application habituelle.

`BackgroundTurnsTest` teste la première autorisation des réponses en arrière-plan sur une installation de test vierge. MockWebServer suspend une réponse, puis la libère après le retour à l’écran d’accueil du téléphone. Le test vérifie que la réponse se termine, que la notification disparaît et que le chat est intact à la réouverture. Un arrêt volontaire et un échec simulé vérifient les indications d’interruption. À partir d’Android 16, la vérification porte sur la demande Live Updates de l’application ; la promotion de la notification dépend du système et des réglages de l’utilisateur.

`LiveUpdatesDeviceProbe` permet de vérifier la barre d’état sur un appareil physique. Sous le profil propriétaire, installez l’application et l’APK de test construits avec `-Pminirp.isolatedTest=true`, puis lancez la sonde avec la commande suivante.

```sh
adb shell am instrument --user 0 -w -r -e inspectLiveUpdates true -e class 'com.minirp.app.LiveUpdatesDeviceProbe#observeBackgroundTurn' com.minichat.app.qa.test/androidx.test.runner.AndroidJUnitRunner
```

Au premier lancement, autorisez les notifications de la version de test isolée. Une réponse de modèle locale permet de vérifier que, depuis l’accueil, la génération se termine et que la notification disparaît. Le test indique aussi si le système l’autorise, si la demande est valide et si la notification a été promue. Une fois les notifications activées, répétez la même séquence pour comparer les réglages système.

Sur ColorOS 17, « Paramètres → Réponses en arrière-plan → Mises à jour en direct » ouvre les réglages de notification de MiniRP. Lorsque l’affichage des activités en direct dans Fluid Cloud y est activé, la réponse en cours apparaît dans Fluid Cloud sur l’accueil. Cette option était initialement désactivée sur l’appareil testé ; la réponse pouvait tout de même se terminer en arrière-plan.
