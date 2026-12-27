<a id="topic-1"></a>

# Interaktive Antworten unter Android

<!-- doc-languages -->
[简体中文](../../../android/generated-ui.md) · [繁體中文](../../zh-TW/android/generated-ui.md) · [English](../../en/android/generated-ui.md) · [日本語](../../ja/android/generated-ui.md) · [한국어](../../ko/android/generated-ui.md) · [Español](../../es/android/generated-ui.md) · [Français](../../fr/android/generated-ui.md) · **Deutsch**
<!-- /doc-languages -->

Unter Android kann ChatAgent den Skill `OpenUI` aktivieren. Seine Beschreibung wird aus der tatsächlich verwendeten OpenUI-Komponentenbibliothek erzeugt. Der Agent kann seine Antwort mit OpenUI gestalten und zwischen beliebigen Absätzen mehrere eigenständige Oberflächen einfügen. Standardmäßig erscheinen sie direkt im Text und lassen sich dort bedienen. Nur wenn im öffnenden Codezaun `openui-lang collapsed` steht, erscheint die Oberfläche als Vorschau. Beim Öffnen nimmt das Panel die verfügbare Höhe ein und sein Inhalt lässt sich scrollen. Die App aktualisiert den jeweiligen Chat-Eintrag während der Ausgabe mit dem konfigurierten Modell und Streamingprotokoll.

Sobald PresetAgent eine neue Vorlage gespeichert hat, führt die Karte „Zur Startseite“ zur Startseite der Vorlage, wo du ein Gespräch beginnen kannst. Arbeitet PresetAgent noch, bleibt die aktuelle Sitzung beim Antippen geöffnet und du wirst gebeten zu warten.

OpenUI bietet Layouts, Diagramme, Tabellen, formatierten Text, Formulare, Schieberegler, Auswahlfelder, Zeichenwerkzeuge und lokale Berechnungen. Karten nutzen MapLibre und können mit einer Ortsauswahl verknüpft werden. Optionale Verbindungslinien zeigen die Reihenfolge der Orte. Koordinaten und Bild-URLs stammen vom Nutzer oder wurden durch eine Suche überprüft.

Tabellen in Chat-Markdown und OpenUI-Karten brechen lange Überschriften und Zellinhalte um. Bei vielen Spalten kannst du innerhalb der Tabelle horizontal scrollen.

`$变量` speichert den Oberflächenzustand. `@Set` und `@Reset` aktualisieren die Ansicht. Formeln und Datenfilter werden lokal ausgewertet. Löst der Nutzer `@ToAssistant` aus, sendet der Host den lesbaren Text als Nutzernachricht zusammen mit den aktuellen Formularfeldern und dem expliziten Kontext. Ein per `$变量` gebundenes Formular gibt die zu übermittelnden Werte ausdrücklich im Kontext an, etwa `@ToAssistant("比较我的方案", {plan: $plan})`. Das UI-Programm wird im Gespräch gespeichert, sodass frühere Oberflächen auch in Verzweigungen erhalten bleiben. Nicht abgesendete Eingaben und lokaler Zustand werden für die laufende App-Sitzung zwischengespeichert.

Die Implementierung liegt in `apps/android/genui`. Gradle erstellt anhand der dortigen npm-Sperrdatei die statischen Ressourcen für das APK. Compose verwaltet den Chat, den Ladezustand und das ausgeklappte Panel. Eine eigene WebView rendert OpenUI aus einer festen lokalen Seite und empfängt Oberflächenereignisse über einen auf den Ursprung beschränkten Nachrichtenkanal. Die Seite führt nur im APK enthaltenen Code aus. Nutzer können HTTPS-Links öffnen. Für die Straßenkarte ist eine Netzwerkverbindung erforderlich.

Vor der Veröffentlichung kann PresetAgent die Kartenentwürfe des aktuellen Plugin-Projekts offline in derselben WebView rendern, Diagnosen, Texte und Bedienelemente auslesen und Interaktionen wiederholen. Formular- und Linkaktionen erscheinen im Vorschauergebnis. Modelle mit Bildeingabe können das gerenderte PNG direkt ansehen. Den Testeinstieg beschreibt der [Leitfaden zur Plugin-Integration](../plugins/automation.md#topic-4).

Probiere diese Anfragen aus:

- „Erstelle einen Reisekostenrechner. Wenn ich die Personenzahl oder die Reisedauer ändere, berechne sofort den neuen Gesamtbetrag.“
- „Vergleiche drei Möglichkeiten in einer umschaltbaren Diagramm- und Tabellenansicht und lass mich anschließend eine auswählen.“
- „Finde drei Sehenswürdigkeiten in Gehweite. Zeige sie auf einer Karte und lass mich durch Antippen die jeweiligen Details aufrufen.“

[Open Intelligent UI](https://github.com/thesysdev/open-intelligent-ui) · [OpenUI Lang](https://github.com/thesysdev/openui) · [MapLibre GL JS](https://maplibre.org/maplibre-gl-js/docs/)
