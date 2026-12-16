<a id="topic-1"></a>

# Agentensuche

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · [繁體中文](../../zh-TW/presets/search.md) · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · [Français](../../fr/presets/search.md) · **Deutsch**
<!-- /doc-languages -->

<a id="topic-2"></a>

## So funktioniert die Agentensuche

Bei aktivierter Agentensuche übergibt die Figur ihre Nachforschungen an einen eigenen Suchagenten. Dieser kann echte Webseiten durchsuchen und bestätigtes Material sowie innerhalb der fiktiven Welt auffindbare Informationen nach den Vorgaben der Vorlage ordnen. Dann gibt er die Ergebnisse an die Figur weiter. Fragt sie etwa in einem fiktiven Hafen nach einer Fährunterbrechung, erhält sie die für sie auffindbaren Bekanntmachungen. Der Nutzer muss nicht jeden Schritt verfolgen. Im Ensemble besitzt jede Figur eine eigene Suchsitzung. Für Ensemble-Vorlagen erläutert das Thema `rooms` außerdem Lebenszyklen, Chat-Beziehungen und Plugin-Zustand.

Bei deaktivierter Agentensuche entscheidet die Figur selbst, wie sie sucht, Webseiten liest und Angaben prüft. Sie übernimmt die Recherche und achtet selbst auf die Übereinstimmung mit der Welt. Websuche ist in beiden Einstellungen möglich. Der Schalter bestimmt, wer sucht und Ergebnisse ordnet. Der tatsächliche Webzugriff hängt auch vom Netzwerk und von den konfigurierten Such- oder Abrufdiensten ab.

Aktiviere die Option, wenn die Perspektive der Figur gewahrt bleiben soll, Weltwissen erst nach und nach sichtbar wird oder die Recherche aufwendig ist. Lass sie aus, wenn eine Spielleitung Regelfragen selbst klären soll oder kaum Recherche anfällt. PresetAgent sollte vor dem Speichern nach deiner Präferenz fragen.

<a id="topic-3"></a>

### Aufgaben verteilen

- `templates/chat.library → template → root → instructions` beschreibt Verhalten, Ausdrucksweise, Entscheidungsspielraum und Grenzen der Figur oder Spielleitung gegenüber dem Spieler.
- `templates/search.library → template → root → instructions` legt Umfang, Verlässlichkeit und Darstellung der Belege fest. Bei Einzelfiguren kommt es auf erreichbare Quellen an, bei Ensembles auf die Figurenperspektive und Chat-Grenzen, bei Tischrollenspielen auf die Trennung zwischen Regeln, Varianten und Szenariomaterial.
- `world.summary`, `world.rules`, `canon` und die Phasenrichtlinien erfassen die Welt. Bei delegierter Suche formulierst du individuelle Chat-Anweisungen aus der Sicht der Figur. Hintergrundwissen gehört in die Welt- und Suchkonfiguration.
- Vereinbart zuerst das gewünschte Erlebnis, dann die anfänglichen Figuren, Chats und den Einstieg. PresetAgent kann alles kurz zusammenfassen und die Bestätigung abwarten, bevor die Vorlage angelegt wird.
