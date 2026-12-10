<a id="topic-1"></a>

# Conectar una suscripción de modelos

<!-- doc-languages -->
[简体中文](../../../project/provider-plans.md) · [繁體中文](../../zh-TW/project/provider-plans.md) · [English](../../en/project/provider-plans.md) · [日本語](../../ja/project/provider-plans.md) · [한국어](../../ko/project/provider-plans.md) · **Español** · [Français](../../fr/project/provider-plans.md) · [Deutsch](../../de/project/provider-plans.md)
<!-- /doc-languages -->

MiniRP es un entorno nativo de rol con agentes basado en el paradigma de los agentes de programación. Sus sesiones pueden invocar herramientas en varios turnos, leer y escribir código y archivos y delegar tareas en subagentes. Las suscripciones que ofrecen una API de modelos estándar pueden conectarse directamente. Antes de usarlas, compruebe en la documentación oficial los clientes, usos, regiones, modelos y condiciones de facturación admitidos.

En Android, elija una plantilla en «Ajustes → Proveedores → Añadir proveedor», introduzca la clave API de la suscripción y active y asigne modelos en «Modelos». Si la API no ofrece una lista, añada el modelo por identificador. En la WebUI de escritorio, elija una plantilla en los ajustes de proveedores e introduzca la clave API y el ID del modelo. La plantilla rellena el protocolo y la URL base. Si la consola de la suscripción muestra una dirección específica de la cuenta, use esa dirección.

<a id="topic-2"></a>

## Plantillas y documentación oficial

- **OpenCode Go** ofrece plantillas Chat Completions, Responses y Messages. Use la clave API del espacio de trabajo suscrito a Go. MiniRP carga la lista desde la API de modelos específica de Go y envía un identificador estable por sesión de agente. [Conectar entornos de terceros](https://opencode.ai/docs/console/harnesses/)
- **Command Code Provider API · GOAT** ofrece Chat Completions, Responses y Messages y filtra los modelos según las interfaces que admiten. Para Claude, elija Messages. GOAT y otros planes con Provider API permiten crear una clave. [Provider API](https://commandcode.ai/docs/provider)
- **Kimi Code** ofrece Chat Completions en China y en el ámbito internacional. Si no hay lista, se propone `kimi-for-coding` como punto de partida; también puede introducir un identificador disponible en su plan, como `k3.1-pro`. MiniRP devuelve el contenido del razonamiento en las solicitudes de herramientas posteriores. [Acceso API y permisos de modelos](https://www.kimi.com/code/docs/)
- **Volcengine Ark Agent Plan** ofrece Chat Completions y Responses. Use una clave propia de Agent Plan; `ark-code-latest` sigue el enrutamiento de la consola. [Conectar herramientas compatibles](https://console.volcengine.com/ark/region%3Acn-beijing/docs/agent-plan-personal-other-tools)
- **BytePlus ModelArk Coding Plan** usa la dirección Chat Completions exclusiva del plan y `ark-code-latest`. La cuota está destinada a herramientas de programación oficialmente admitidas; compruebe su uso antes de configurar. [Inicio rápido](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-get-started) · [Usos permitidos](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-faq?redirect=1)
- **Alibaba Cloud Model Studio** ofrece Coding Plan y Token Plan. Use la clave dedicada y los identificadores de modelo correspondientes a su plan. [URL base y usos por plan](https://help.aliyun.com/zh/model-studio/base-url)
- **MiniMax M Plan** ofrece Chat Completions en China y en el ámbito internacional. Introduzca la clave de suscripción de la plataforma correspondiente. Se pueden mostrar razonamiento y respuesta por separado. [China](https://platform.minimax.cn/docs/m-plan/other-tools) · [Internacional](https://platform.minimax.io/docs/m-plan/other-tools)
- **Xiaomi MiMo Token Plan** ofrece tres plantillas de clúster: China, Singapur y Europa. Elija según la dirección de la consola y añada la clave correspondiente. [Conexión rápida](https://mimo.mi.com/docs/zh-CN/tokenplan/Token%20Plan/quick-access)
- **Tencent Cloud TokenHub Token Plan** usa la clave dedicada y los identificadores de modelos indicados para el plan general o Hy. [Inicio de la edición personal](https://cloud.tencent.com/document/product/1823/130119/)
- **Baidu Qianfan Token Plan**: obtenga la clave de suscripción en Qianfan y elija un modelo incluido en el plan. Use la dirección Qianfan V2. [Ejemplo de conexión](https://cloud.baidu.com/doc/qianfan/s/Smovaaszj) · [Plan personal](https://cloud.baidu.com/product/qianfan_home/token_plan_personal.html)
- **Huawei Cloud MaaS Token Plan** usa la dirección `/plan/v2` del plan y el identificador del modelo elegido. [Parámetros oficiales](https://support.huaweicloud.com/Token-Plan-maas/tokenplan-maas-0008.html)
- **iFlytek Astron Token Plan** usa la dirección dedicada al Token Plan. La plantilla puede rellenar el identificador `astron-code-latest`. [Guía de conexión del plan](https://www.xfyun.cn/doc/spark/TokenPlan.html)
- **StepFun Step Plan** ofrece plantillas para China y el ámbito internacional con la entrada regional `/step_plan/v1`. [China](https://platform.stepfun.com/step-plan) · [Internacional](https://platform.stepfun.ai/step-plan) · [Ejemplo para agentes](https://docs.openclaw.ai/providers/stepfun)
- **Kilo Pass** se usa mediante Kilo Gateway API con una clave personal. Tras suscribirse, compruebe la cuota disponible y la facturación en Kilo. [Clave API](https://kilo.ai/docs/gateway/authentication) · [Planes y facturación](https://kilo.ai/inference)
- **Synthetic** usa la interfaz de modelos compatible con OpenAI. Se aplican las cuotas y condiciones de facturación que muestra su cuenta. [Chat Completions](https://dev.synthetic.new/docs/openai/chat-completions) · [Planes y cuotas](https://synthetic.new/rate-limits)
- **Ollama Cloud** usa el protocolo nativo de Ollama y una clave API creada desde la cuenta de Ollama. [API de modelos en la nube](https://docs.ollama.com/cloud)

Los usuarios de ChatGPT Pro o Business que cumplan los requisitos pueden solicitar los créditos oficiales vinculados a una organización API y configurar la plantilla **OpenAI** existente con la clave API de un proyecto de esa organización. [Créditos API de suscripción](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)

Los usuarios de Claude Max, Ultra o Team que cumplan los requisitos pueden solicitar créditos API para una organización de Claude Console y usar una clave de esa organización en la plantilla **Anthropic** existente. [Créditos API de suscripción Claude](https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan)

Compruebe por separado la compatibilidad técnica y la elegibilidad de cada suscripción. Por ejemplo, los créditos GLM Coding Plan de Z.ai se limitan a las herramientas admitidas, mientras que la plantilla **Z.ai** de MiniRP corresponde a la API de la plataforma. [Preguntas frecuentes de GLM Coding Plan](https://docs.z.ai/devpack/faq)
