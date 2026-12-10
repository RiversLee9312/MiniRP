<a id="topic-1"></a>

# 모델 구독 연결

<!-- doc-languages -->
[简体中文](../../../project/provider-plans.md) · [繁體中文](../../zh-TW/project/provider-plans.md) · [English](../../en/project/provider-plans.md) · [日本語](../../ja/project/provider-plans.md) · **한국어** · [Español](../../es/project/provider-plans.md) · [Français](../../fr/project/provider-plans.md) · [Deutsch](../../de/project/provider-plans.md)
<!-- /doc-languages -->

MiniRP는 코딩 에이전트 방식을 채택한 네이티브 Agentic RP Harness입니다. 세션에서 여러 턴에 걸쳐 도구를 호출하고 코드와 파일을 읽고 쓰며 하위 에이전트에 작업을 위임할 수 있습니다. 표준 모델 API를 제공하는 구독은 MiniRP에 직접 연결할 수 있습니다. 요금제를 사용하기 전 공식 안내에서 지원 클라이언트, 용도, 지역, 모델, 과금 규칙을 확인하세요.

Android의 ‘설정 → 제공자 → 제공자 추가’에서 템플릿을 선택하고 요금제 API Key를 입력한 뒤 ‘모델’에서 모델을 활성화하고 배정합니다. API가 모델 목록을 제공하지 않으면 ID로 추가할 수 있습니다. 데스크톱 WebUI의 제공자 설정에서는 템플릿을 선택하고 API 키와 모델 ID를 입력합니다. 템플릿이 프로토콜과 Base URL을 채웁니다. 콘솔에 계정 전용 주소가 나오면 그 주소를 사용하세요.

<a id="topic-2"></a>

## 템플릿 및 공식 안내

- **OpenCode Go**는 Chat Completions, Responses, Messages 템플릿을 제공합니다. Go 구독 워크스페이스의 API Key를 사용합니다. MiniRP는 별도 Go 모델 API에서 목록을 가져오고 에이전트 세션별로 고정 식별자를 보냅니다. [서드파티 Harness 연결](https://opencode.ai/docs/console/harnesses/)
- **Command Code Provider API · GOAT**는 Chat Completions, Responses, Messages 템플릿을 제공하며 모델이 지원하는 API에 맞춰 목록을 필터링합니다. Claude는 Messages를 선택합니다. GOAT 또는 Provider API를 포함하는 요금제에서 API Key를 생성할 수 있습니다. [Provider API](https://commandcode.ai/docs/provider)
- **Kimi Code**는 중국 및 해외 Chat Completions 템플릿을 제공합니다. 모델 목록이 없을 때 시작값으로 `kimi-for-coding`를 표시하며 요금제에서 실제 제공하는 `k3.1-pro` 등의 모델 ID를 입력할 수 있습니다. MiniRP는 후속 도구 호출 요청에 추론 내용을 돌려보냅니다. [API 연결 및 모델 권한](https://www.kimi.com/code/docs/)
- **Volcengine Ark Agent Plan(火山方舟)**은 Chat Completions 및 Responses를 제공합니다. Agent Plan 전용 Key를 사용하며 `ark-code-latest`는 콘솔의 모델 라우팅을 따릅니다. [호환 도구 연결](https://console.volcengine.com/ark/region%3Acn-beijing/docs/agent-plan-personal-other-tools)
- **BytePlus ModelArk Coding Plan**은 요금제 전용 Chat Completions 주소 및 `ark-code-latest`를 사용합니다. 할당량은 공식 지원 개발 도구용이므로 설정 전 용도를 확인하세요. [빠른 시작](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-get-started) · [사용 범위](https://docs.byteplus.com/en/docs/modelark/coding-plan-personal-faq?redirect=1)
- **Alibaba Cloud Model Studio(阿里云百炼)**는 Coding Plan과 Token Plan 템플릿을 제공합니다. 각 요금제의 전용 Key와 모델 ID를 사용합니다. [요금제별 Base URL과 용도](https://help.aliyun.com/zh/model-studio/base-url)
- **MiniMax M Plan**은 중국 및 해외 Chat Completions 템플릿을 제공합니다. 해당 플랫폼의 구독 Key를 입력하며 추론과 답변을 별도로 표시할 수 있습니다. [중국](https://platform.minimax.cn/docs/m-plan/other-tools) · [해외](https://platform.minimax.io/docs/m-plan/other-tools)
- **Xiaomi MiMo Token Plan**은 중국, 싱가포르, 유럽 세 클러스터의 템플릿을 제공합니다. 요금제 콘솔 주소에 맞춰 클러스터를 선택하고 해당 Key를 입력합니다. [빠른 연결](https://mimo.mi.com/docs/zh-CN/tokenplan/Token%20Plan/quick-access)
- **Tencent Cloud TokenHub Token Plan**은 요금제 전용 Key와 일반 또는 Hy 요금제에 나열된 모델 ID를 사용합니다. [개인용 빠른 시작](https://cloud.tencent.com/document/product/1823/130119/)
- **Baidu Qianfan Token Plan**은 Qianfan에서 구독 전용 Key를 받아 지원 모델을 선택합니다. Qianfan V2 주소를 사용합니다. [연결 예제](https://cloud.baidu.com/doc/qianfan/s/Smovaaszj) · [개인 요금제](https://cloud.baidu.com/product/qianfan_home/token_plan_personal.html)
- **Huawei Cloud MaaS Token Plan**은 전용 `/plan/v2` 주소와 선택한 모델 ID를 사용합니다. [공식 연결 매개변수](https://support.huaweicloud.com/Token-Plan-maas/tokenplan-maas-0008.html)
- **iFlytek Astron Token Plan**은 Token Plan 전용 주소를 사용합니다. 모델 ID `astron-code-latest`는 템플릿으로 채울 수 있습니다. [요금제 연결 안내](https://www.xfyun.cn/doc/spark/TokenPlan.html)
- **StepFun Step Plan**은 중국 및 해외 템플릿을 제공하며 각 지역의 `/step_plan/v1` 진입점을 사용합니다. [중국](https://platform.stepfun.com/step-plan) · [해외](https://platform.stepfun.ai/step-plan) · [에이전트 연결 예제](https://docs.openclaw.ai/providers/stepfun)
- **Kilo Pass**는 Kilo Gateway API 및 개인 API Key로 사용합니다. 구독 후 Kilo에서 사용 가능한 할당량과 과금 방식을 확인하세요. [API Key](https://kilo.ai/docs/gateway/authentication) · [요금제 및 과금](https://kilo.ai/inference)
- **Synthetic**은 OpenAI 호환 모델 진입점을 사용하며 계정에 표시된 할당량과 과금 방식이 적용됩니다. [Chat Completions](https://dev.synthetic.new/docs/openai/chat-completions) · [요금제 및 할당량](https://synthetic.new/rate-limits)
- **Ollama Cloud**는 Ollama 기본 프로토콜과 Ollama 계정에서 발급한 API Key를 사용합니다. [클라우드 모델 API](https://docs.ollama.com/cloud)

조건에 맞는 ChatGPT Pro 또는 Business 사용자는 공식 경로에서 API 조직에 연결되는 크레딧을 받은 뒤 해당 조직의 프로젝트 API Key로 기존 **OpenAI** 템플릿을 설정할 수 있습니다. [구독 API 크레딧](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)

조건에 맞는 Claude Max, Ultra 또는 Team 사용자는 Claude Console 조직에 API 크레딧을 받고 해당 조직의 API Key로 기존 **Anthropic** 템플릿을 설정할 수 있습니다. [Claude 구독 API 크레딧](https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan)

각 서비스의 기술적 호환성과 구독 사용 자격을 별도로 확인하세요. 예를 들어 Z.ai의 GLM Coding Plan 할당량은 지원 도구에서만 사용할 수 있으며 MiniRP의 **Z.ai** 템플릿은 플랫폼 API에 해당합니다. [GLM Coding Plan FAQ](https://docs.z.ai/devpack/faq)
