<a id="topic-1"></a>

# Ein Modellabonnement anbinden

<!-- doc-languages -->
[简体中文](../../../project/provider-plans.md) · [繁體中文](../../zh-TW/project/provider-plans.md) · [English](../../en/project/provider-plans.md) · [日本語](../../ja/project/provider-plans.md) · [한국어](../../ko/project/provider-plans.md) · [Español](../../es/project/provider-plans.md) · [Français](../../fr/project/provider-plans.md) · **Deutsch**
<!-- /doc-languages -->

MiniRP ist eine native Laufzeit für agentengestützte Rollenspiele nach dem Vorbild von Coding-Agenten. Sitzungen können über mehrere Runden Werkzeuge aufrufen, Code und Dateien bearbeiten und Aufgaben delegieren. Abonnements mit standardisierter Modell-API lassen sich direkt anbinden. Prüfe vor Verwendung eines Tarifs die offiziellen Angaben zu zugelassenen Clients, Einsatz, Region, Modellen und Abrechnung.

Wähle unter Android in Einstellungen → Anbieter → Anbieter hinzufügen eine Vorlage, trage den API-Schlüssel des Tarifs ein und aktiviere die Modelle anschließend unter Modelle und weise sie dort zu. Fehlt eine Modellliste, kannst du ein Modell per ID hinzufügen. In der Desktop-WebUI wählst du in den Anbietereinstellungen eine Vorlage und gibst API-Schlüssel und Modell-ID ein. Die Vorlage setzt Protokoll und Basis-URL. Zeigt die Tarifkonsole eine kontospezifische Adresse, verwende diese.

<a id="topic-2"></a>

## Vorlagen und offizielle Dokumentation

- **OpenCode Go** bietet Vorlagen für Chat Completions, Responses und Messages. Verwende den API-Schlüssel eines Arbeitsbereichs mit Go-Abo. MiniRP lädt die Liste über die separate Go-Modellschnittstelle und sendet pro Agentensitzung eine stabile Sitzungskennung. [Anbindung externer Harnesses](https://opencode.ai/docs/console/harnesses/)
- **Command Code Provider API · GOAT** bietet Vorlagen für Chat Completions, Responses und Messages. Die Modellliste wird automatisch nach Protokollunterstützung gefiltert. Für Claude wählst du Messages. In GOAT und anderen Tarifen mit Provider API lassen sich API-Schlüssel erstellen. [Provider API](https://commandcode.ai/docs/provider)
- **Kimi Code** bietet Chat-Completions-Vorlagen für China und internationale Konten. Ohne Modellliste erscheint `kimi-for-coding` als Ausgangspunkt. Du kannst eine vom Tarif tatsächlich freigegebene Modell-ID wie `k3.1-pro` eintragen. MiniRP sendet bei folgenden Werkzeuganfragen den Denkinhalt zurück. [API-Zugang und Modellrechte](https://www.kimi.com/code/docs/)
- **Volcengine Ark Agent Plan** bietet Vorlagen für Chat Completions und Responses. Verwende den eigenen Agent-Plan-Schlüssel. `ark-code-latest` folgt dem Modellrouting der Konsole. [Kompatible Werkzeuge anbinden](https://console.volcengine.com/ark/region%3Acn-beijing/docs/agent-plan-personal-other-tools)
- **BytePlus ModelArk Coding Plan** verwendet die eigene Chat-Completions-Adresse des Tarifs und `ark-code-latest`. Das Kontingent gilt für offiziell unterstützte Coding-Werkzeuge. Prüfe vorher deinen Einsatzzweck. [Schnellstart](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-get-started) · [Nutzungsbereich](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-faq?redirect=1)
- **Alibaba Cloud Model Studio** bietet Vorlagen für Coding Plan und Token Plan. Nutze den jeweiligen speziellen Schlüssel und die passende Modell-ID. [Basis-URLs und Einsatzzwecke der Tarife](https://help.aliyun.com/zh/model-studio/base-url)
- **MiniMax M Plan** bietet Chat-Completions-Vorlagen für China und internationale Konten. Verwende den Aboschlüssel der jeweiligen Plattform. Denkverlauf und Antwort können getrennt angezeigt werden. [China](https://platform.minimax.cn/docs/m-plan/other-tools) · [International](https://platform.minimax.io/docs/m-plan/other-tools)
- **Xiaomi MiMo Token Plan** bietet Vorlagen für Cluster in China, Singapur und Europa. Wähle anhand der Adresse in der Tarifkonsole den passenden Cluster und trage dessen Schlüssel ein. [Schnellstart](https://mimo.mi.com/docs/zh-CN/tokenplan/Token%20Plan/quick-access)
- **Tencent Cloud TokenHub Token Plan** nutzt einen eigenen Tarifschlüssel und eine im allgemeinen oder Hy-Tarif aufgeführte Modell-ID. [Schnellstart für Privatkunden](https://cloud.tencent.com/document/product/1823/130119/)
- **Baidu Qianfan Token Plan:** Hole in Qianfan einen eigenen Aboschlüssel und wähle ein unterstütztes Modell. Der Tarif verwendet die Qianfan-V2-Adresse. [Anbindungsbeispiel](https://cloud.baidu.com/doc/qianfan/s/Smovaaszj) · [Privattarif](https://cloud.baidu.com/product/qianfan_home/token_plan_personal.html)
- **Huawei Cloud MaaS Token Plan** verwendet die tarifspezifische Adresse `/plan/v2` und die gewählte Modell-ID. [Offizielle Anschlussparameter](https://support.huaweicloud.com/Token-Plan-maas/tokenplan-maas-0008.html)
- **iFlytek Astron Token Plan** verwendet die eigene Token-Plan-Adresse. Die Vorlage kann die Modell-ID `astron-code-latest` eintragen. [Anbindungsanleitung](https://www.xfyun.cn/doc/spark/TokenPlan.html)
- **StepFun Step Plan** bietet Vorlagen für China und internationale Konten mit dem jeweiligen regionalen `/step_plan/v1`-Endpunkt. [China](https://platform.stepfun.com/step-plan) · [International](https://platform.stepfun.ai/step-plan) · [Beispiel für Agentenanbindung](https://docs.openclaw.ai/providers/stepfun)
- **Kilo Pass** nutzt die Kilo Gateway API mit persönlichem API-Schlüssel. Prüfe nach Abschluss des Abos Kontingent und Abrechnung in Kilo. [API-Schlüssel](https://kilo.ai/docs/gateway/authentication) · [Tarife und Abrechnung](https://kilo.ai/inference)
- **Synthetic** verwendet einen OpenAI-kompatiblen Modellendpunkt. Beachte das im Konto angezeigte Kontingent und die Abrechnung. [Chat Completions](https://dev.synthetic.new/docs/openai/chat-completions) · [Tarife und Kontingente](https://synthetic.new/rate-limits)
- **Ollama Cloud** nutzt das native Ollama-Protokoll und einen im Ollama-Konto erzeugten API-Schlüssel. [Cloud-Modell-API](https://docs.ollama.com/cloud)

Berechtigte Nutzer von ChatGPT Pro oder Business können über den offiziellen Weg Guthaben für ihre API-Organisation beanspruchen und anschließend die vorhandene **OpenAI**-Vorlage mit einem Projekt-API-Schlüssel dieser Organisation konfigurieren. [API-Guthaben aus einem Abonnement](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)

Berechtigte Nutzer von Claude Max, Ultra oder Team können API-Guthaben für eine Claude-Console-Organisation erhalten und die vorhandene **Anthropic**-Vorlage mit deren API-Schlüssel konfigurieren. [API-Guthaben aus Claude-Abos](https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan)

Prüfe technische Kompatibilität und Tarifberechtigung getrennt. Das Kontingent des GLM Coding Plan von Z.ai gilt beispielsweise nur für unterstützte Werkzeuge. Die **Z.ai**-Vorlage in MiniRP verwendet die Plattform-API. [FAQ zum GLM Coding Plan](https://docs.z.ai/devpack/faq)
