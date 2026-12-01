<a id="topic-1"></a>

# Réponses interactives sur Android

<!-- doc-languages -->
[简体中文](../../../android/generated-ui.md) · [繁體中文](../../zh-TW/android/generated-ui.md) · [English](../../en/android/generated-ui.md) · [日本語](../../ja/android/generated-ui.md) · [한국어](../../ko/android/generated-ui.md) · [Español](../../es/android/generated-ui.md) · **Français** · [Deutsch](../../de/android/generated-ui.md)
<!-- /doc-languages -->

Sur Android, ChatAgent peut activer la compétence `interactive-ui` selon les besoins. Sa description est générée à partir de la bibliothèque de composants OpenUI effectivement chargée. L’agent peut utiliser OpenUI pour mettre sa réponse en page et insérer plusieurs interfaces indépendantes entre les paragraphes. Par défaut, elles apparaissent dans le texte et sont immédiatement interactives. Si l’agent précise `openui-lang collapsed` dans la balise d’ouverture du bloc, l’interface apparaît en aperçu. Au toucher, le panneau occupe toute la hauteur disponible et son contenu défile. L’application actualise le message correspondant à mesure que le modèle répond, avec le modèle et le protocole de diffusion configurés.

Lorsque PresetAgent a enregistré le nouveau scénario, il présente une carte « Retour à l’accueil ». Ce bouton ramène à l’accueil du scénario pour commencer une conversation. Si l’agent du scénario ou celui des extensions travaille encore, le bouton laisse la conversation ouverte et invite à patienter.

OpenUI propose des composants de mise en page, des graphiques, des tableaux, du texte enrichi, des formulaires, des curseurs, des sélecteurs, des outils de dessin et des calculs locaux. Les cartes MapLibre peuvent être liées à un sélecteur de lieux. Un tracé facultatif indique leur ordre. Le modèle utilise des coordonnées et des URL d’images fournies par l’utilisateur ou vérifiées par une recherche.

Dans les tableaux Markdown du chat et ceux des cartes OpenUI, les longs en-têtes et le contenu des cellules passent à la ligne. Si les colonnes sont nombreuses, faites défiler le tableau horizontalement.

`$变量` conserve l’état de l’interface. `@Set` et `@Reset` la mettent à jour. Les formules et les filtres sont évalués localement. Lorsque l’utilisateur déclenche `@ToAssistant`, l’hôte envoie le texte lisible comme message utilisateur, avec les champs du formulaire et le contexte explicite. Un formulaire lié par `$变量` doit inscrire les valeurs à transmettre dans le contexte, par exemple `@ToAssistant("比较我的方案", {plan: $plan})`. Le programme d’interface fait partie de la conversation ; une branche conserve les interfaces antérieures. Les saisies non envoyées et l’état local restent en cache pendant la session de l’application.

L’implémentation se trouve dans `apps/android/genui`. Gradle utilise le fichier de verrouillage npm de ce répertoire pour construire les ressources statiques de l’APK. Compose gère le chat, le chargement et le panneau déployé. Une WebView dédiée charge une page locale fixe, affiche OpenUI et reçoit les événements d’interface par un canal limité à l’origine autorisée. La page exécute uniquement le code livré dans l’APK. L’utilisateur peut ouvrir des liens HTTPS ; la carte télécharge le fond de plan via le réseau.

Avant publication, PluginAgent peut afficher ses cartes de brouillon hors ligne dans la même WebView, consulter le diagnostic, le texte et les contrôles, et rejouer les interactions. L’aperçu consigne les actions sur les formulaires et les liens. Les modèles acceptant les images peuvent aussi examiner le PNG rendu. Voir le [guide d’intégration des extensions](../plugins/automation.md#topic-4) pour lancer ces tests.

Pour essayer, demandez par exemple :

- « Crée un calculateur de budget de voyage. Je dois pouvoir changer le nombre de personnes et de jours et voir le total se recalculer immédiatement. »
- « Compare trois solutions. Permets-moi de basculer entre un graphique et un tableau, puis de choisir une solution. »
- « Trouve trois sites accessibles à pied, situe-les sur une carte et affiche leurs détails quand je les sélectionne. »

[Open Intelligent UI](https://github.com/thesysdev/open-intelligent-ui) · [OpenUI Lang](https://github.com/thesysdev/openui) · [MapLibre GL JS](https://maplibre.org/maplibre-gl-js/docs/)
