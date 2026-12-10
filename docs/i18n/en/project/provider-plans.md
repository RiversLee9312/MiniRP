<a id="topic-1"></a>

# Connect a model subscription

<!-- doc-languages -->
[简体中文](../../../project/provider-plans.md) · [繁體中文](../../zh-TW/project/provider-plans.md) · **English** · [日本語](../../ja/project/provider-plans.md) · [한국어](../../ko/project/provider-plans.md) · [Español](../../es/project/provider-plans.md) · [Français](../../fr/project/provider-plans.md) · [Deutsch](../../de/project/provider-plans.md)
<!-- /doc-languages -->

MiniRP is a native agentic role-playing harness built on the coding-agent model. Its sessions can call tools across multiple turns, read and write code and files, and delegate tasks to subagents. Subscriptions that expose a standard model API can connect directly. Before using a plan, check its official requirements for clients, use cases, regions, models and billing.

On Android choose a template under Settings → Providers → Add provider, enter the plan’s API key, then enable and assign models under Models. Add a model by ID if the endpoint lacks a model list. In the desktop WebUI, choose a template in provider settings and enter the API key and model ID. Templates fill in the protocol and base URL. Use the account-specific address from your plan console if one is shown.

<a id="topic-2"></a>

## Templates and official documentation

- **OpenCode Go** has Chat Completions, Responses and Messages templates. Use an API key from a workspace subscribed to Go. MiniRP loads models from the separate Go model endpoint and sends a stable session identifier for each agent session. [Third-party harness integration](https://opencode.ai/docs/console/harnesses/)
- **Command Code Provider API · GOAT** has Chat Completions, Responses and Messages templates. Model lists are filtered by supported protocol. Choose Messages for Claude. GOAT and other plans that include the Provider API can create API keys. [Provider API](https://commandcode.ai/docs/provider)
- **Kimi Code** offers Chat Completions templates for China and international accounts. Without a model list, `kimi-for-coding` is shown as a starting point. You can enter any model ID your plan actually provides, such as `k3.1-pro`. MiniRP sends reasoning content back in subsequent tool-call requests. [API access and model permissions](https://www.kimi.com/code/docs/)
- **Volcengine Ark Agent Plan** offers Chat Completions and Responses templates. Use the dedicated Agent Plan key. `ark-code-latest` follows the console’s model routing. [Compatible tool integration](https://console.volcengine.com/ark/region%3Acn-beijing/docs/agent-plan-personal-other-tools)
- **BytePlus ModelArk Coding Plan** uses its dedicated Chat Completions address and `ark-code-latest`. Plan credits apply to officially supported coding tools. Check your use case before configuring. [Quickstart](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-get-started) · [Scope of use](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-faq?redirect=1)
- **Alibaba Cloud Model Studio** offers Coding Plan and Token Plan templates. Use the corresponding dedicated key and model ID. [Plan endpoints and uses](https://help.aliyun.com/zh/model-studio/base-url)
- **MiniMax M Plan** has Chat Completions templates for China and international accounts. Enter the subscription key for the corresponding platform. Reasoning and responses can be shown separately. [China](https://platform.minimax.cn/docs/m-plan/other-tools) · [International](https://platform.minimax.io/docs/m-plan/other-tools)
- **Xiaomi MiMo Token Plan** has templates for China, Singapore and Europe. Select the cluster matching the address in your plan console, then enter its key. [Quickstart](https://mimo.mi.com/docs/zh-CN/tokenplan/Token%20Plan/quick-access)
- **Tencent Cloud TokenHub Token Plan** uses a dedicated plan key and a model ID listed for the general or Hy plan. [Personal edition quickstart](https://cloud.tencent.com/document/product/1823/130119/)
- **Baidu Qianfan Token Plan:** obtain a subscription-specific key from Qianfan and select a supported model. This plan uses the Qianfan V2 address. [Integration example](https://cloud.baidu.com/doc/qianfan/s/Smovaaszj) · [Personal plans](https://cloud.baidu.com/product/qianfan_home/token_plan_personal.html)
- **Huawei Cloud MaaS Token Plan** uses the plan-specific `/plan/v2` address and your chosen model ID. [Official connection parameters](https://support.huaweicloud.com/Token-Plan-maas/tokenplan-maas-0008.html)
- **iFlytek Astron Token Plan** uses the dedicated Token Plan address. The template can fill in model ID `astron-code-latest`. [Plan integration guide](https://www.xfyun.cn/doc/spark/TokenPlan.html)
- **StepFun Step Plan** provides Chinese and international templates, using each region’s `/step_plan/v1` endpoint. [China](https://platform.stepfun.com/step-plan) · [International](https://platform.stepfun.ai/step-plan) · [Agent integration example](https://docs.openclaw.ai/providers/stepfun)
- **Kilo Pass** uses the Kilo Gateway API with a personal API key. After subscribing check available credits and billing in Kilo. [API key](https://kilo.ai/docs/gateway/authentication) · [Plans and billing](https://kilo.ai/inference)
- **Synthetic** uses an OpenAI-compatible model endpoint. Follow the quota and billing terms displayed in your account. [Chat Completions](https://dev.synthetic.new/docs/openai/chat-completions) · [Plans and quotas](https://synthetic.new/rate-limits)
- **Ollama Cloud** uses the native Ollama protocol and an API key created in your Ollama account. [Cloud model API](https://docs.ollama.com/cloud)

Eligible ChatGPT Pro or Business users can claim credits linked to their API organization through the official channel, then configure the existing **OpenAI** template with a project API key from that organization. [Subscription API credits](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)

Eligible Claude Max, Ultra or Team users can claim API credits for a Claude Console organization and configure the existing **Anthropic** template with that organization’s API key. [Claude subscription API credits](https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan)

Check technical compatibility and subscription eligibility separately. For example, Z.ai’s GLM Coding Plan credits apply only to its supported tools. MiniRP’s **Z.ai** template targets the platform API. [GLM Coding Plan FAQ](https://docs.z.ai/devpack/faq)
