# AI Translation Network (Auto Translation Core)

**[繁體中文](README.md) | [简体中文](README.zh-CN.md) | [English](README.en.md) | [日本語](README.ja.md) | 한국어**

림월드(RimWorld)를 위한 AI 보조 번역 및 현지화 관리 모드입니다. 누락된 XML 번역과 코드에 직접 작성된 UI 문구를 보완하고 기존 번역 팩을 관리할 수 있습니다. 원본 모드를 직접 수정하지 않고 게임 안에서 번역을 분석, 생성, 편집 및 적용할 수 있습니다.

## 🌐 공식 Discord 커뮤니티

**RimWorld 모드를 원하는 언어로 자동 번역하세요.** AI Translation Network 공식 Discord에서 AI 번역과 현지화에 대해 이야기하고, 배포 권한이 있는 번역물을 공유할 수 있습니다. 설치와 API 설정에 대한 질문, 오류 및 모드 호환성 제보를 환영합니다. 한국어 채널이 있습니다.

[공식 Discord 참여하기](https://discord.gg/nkyshWTqcE)

## 📢 버전 상태

| 버전 | RimWorld | 상태 |
| --- | --- | --- |
| 현재 `main` 브랜치 | 1.5 / 1.6 | 기존 소스 코드, V4.6 미병합 |
| V4.6 개발 버전 (`4.6.2612040203`) | 1.5 / 1.6 / 1.7 프로젝트 | [PR #3](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/pull/3), 내부 테스트 / 개발 중 |

> **V4.6은 아직 정식 병합되지 않았으며 이 저장소의 Releases에도 배포되지 않았습니다.** 아래 V4.6 기능과 사용 방법은 2026년 12월 4일에 갱신된 PR 소스 및 개발 기록을 바탕으로 정리했습니다. 현재 main 또는 Steam 창작마당 버전에 모든 기능이 포함되었다는 의미는 아닙니다. 실제 설치한 버전에 맞게 이용해 주세요.

- [GitHub Releases](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/releases)
- [V4.6 개발 현황 및 전체 PR](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/pull/3)

## ✨ 핵심 기능

- **XML 번역 자동 보완:** Keyed, DefInjected, Defs를 스캔해 번역 누락 항목을 찾습니다. Languages 폴더가 완전하지 않은 모드도 포함합니다.
- **기존 번역 우선:** 모드에 포함된 번역과 서드파티 번역 팩을 활용해 불필요한 AI 호출을 줄입니다. 중국어 번체·간체 변환과 기존 번역 메모리도 지원합니다.
- **여러 AI 모델 및 사용자 지정 API:** 클라우드 서비스를 이용하거나 호환되는 Base URL을 통해 LM Studio, Ollama, vLLM 등의 로컬 서비스를 연결할 수 있습니다. API 키 필요 여부는 서버 설정에 따라 달라집니다.
- **UI 번역:** 일반 XML 언어 파일로 번역할 수 없는 버튼, 툴팁, 하드코딩된 UI 문구를 보완합니다. 지원 범위와 가로채기 방식은 버전에 따라 다릅니다.
- **독립 번역 팩:** 원본 모드를 직접 수정하지 않고 `Mods/!Translation_AI_Pack`을 생성합니다.
- **게임 내 관리:** 기존 번역 편집, 클라우드 번역 팩, 핫 리로드 및 작업 로그를 제공합니다.

## 🚀 V4.6 개발 버전 주요 변경 사항

### 1. RimWorld 1.7 호환 프로젝트

.NET 10 기반의 RimWorld 1.7 프로젝트를 추가했습니다. 1.5／1.6과 핵심 C# 소스를 공유하며 HttpClient, 어셈블리 해석, Harmony 및 버전별 SQLite 종속성을 적용합니다.

PR에는 Windows RimWorld 1.7.5000 Release 빌드 성공(오류 0개, 기존 경고 3개)과 로컬 테스트 디렉터리 배치 기록이 있습니다. **최종 게임 내 기능 및 화면 검증은 완료되지 않았습니다.**

### 2. 번역 작업대: 다섯 개의 독립 단계

단일 번역 파이프라인에서 작업, 분류 결과 및 번역을 통합 관리하는 작업대로 전환합니다.

| 단계 | 기능 |
| --- | --- |
| XML 분석 | 언어 파일, Def 상속, 후보 문구를 로컬에서 분석해 번역이 필요한지 판단 |
| DLL 분석 | 선택 기능. 어셈블리 안의 플레이어 대상 하드코딩 문구 후보를 정적 분석 |
| 모의 실행 | AI에 요청을 보내지 않고 검토 및 번역 Token 사용량을 추정 |
| AI 검토 | 선택된 범위의 후보 항목에 번역이 필요한지 분류 |
| AI 번역 | 번역이 필요하고 유효한 번역문이 없는 항목만 처리 |

XML 및 DLL 분석은 공통 분석 진입점을 사용하고 다른 단계는 독립적으로 실행할 수 있습니다. 원클릭 번역은 설정에 따라 분석, 선택적 DLL 분석과 AI 검토, 번역을 순서대로 수행합니다. 모의 실행은 독립 기능이며 원클릭 번역에 포함되지 않습니다. 저장된 유효 결과를 재사용할 수 있습니다.

XML 분석은 이름이 지정된 부모 Def의 상속, 유효 콘텐츠 디렉터리, 조건 노드, 중첩 목록을 처리합니다. 중국어 판별을 개선했으며 불확실한 자연어 후보는 추가 검토 대상으로 남겨 기술 문자열을 무조건 번역하지 않습니다.

### 3. SQLite 번역 및 작업 관리

로컬 SQLite 데이터베이스에 안정적인 항목 ID, 원문 해시, 분류, 번역 출처, 분석 결과와 상태를 저장합니다. 독립 번역 팩을 통해 유효한 번역을 게임에 제공합니다.

유효 번역의 적용 우선순위(높은 순서):

**수동 번역 → 서드파티 수동 번역 → 모드 자체 번역 → 클라우드 번역 → 로컬 AI 번역**

- 원문이 일치하는 유효한 번역은 항목별로 재사용합니다.
- 로드된 모드 전체에서 검색, 필터링, 개별 수동 편집 및 검토 결과 관리가 가능합니다.
- 관리 메뉴에서 이전 XML 번역의 누락분을 가져올 수 있습니다. AI 호출이나 기존 파일 삭제 없이 진행하며, 원문이 기록되지 않은 이전 XML의 경우 원문 변경 여부를 검증할 수 없습니다.
- 수동 관리 참고 사전 및 내장 공식 용어 초기 데이터를 통해 AI에 용어와 문맥을 제공합니다. 자동 사전 학습이나 강제 일괄 치환은 하지 않습니다.
- `{0}` 등의 자리 표시자, 서식 인수와 보호 토큰을 검사하고 실패 결과를 기록하며 제한된 횟수만 재시도합니다.

데이터베이스는 `Mods/!Translation_AI_Pack/Database/AutoTranslationCore.sqlite3`에 저장되며, 동일한 게임 설치 디렉터리에서 게임 버전을 업그레이드할 때 기존 데이터를 유지합니다.

### 4. 두 가지 UI 번역 모드

| 모드 | 용도 |
| --- | --- |
| UI 가로채기 | 실행 중의 UI 문구 번역을 보완하며 독립 JSON 캐시를 사용합니다. 작업대는 XML만 처리합니다 |
| DLL 분석 | 어셈블리의 후보 문자열을 정적 분석하고, 선택적으로 임시 UI 수집 기록과 지정된 DLL 번역을 이용합니다 |

새 설정은 UI 가로채기 모드를 선택하지만 UI 가로채기 활성화 및 새 문구 자동 번역은 모두 기본적으로 꺼져 있어 필요할 때 직접 켜야 합니다. DLL 분석 모드는 저장된 DLL 번역 적용이 기본적으로 활성화됩니다. 모드를 전환하면 진행 중인 처리와 임시 수집을 먼저 중단하고 기존 번역과 설정을 유지합니다. DLL 분석 모드로 돌아와도 임시 수집은 꺼진 상태로 남습니다.

복잡하게 연결되는 동적 문자열, 특수 UI 호출, 일부 하드코딩 문구 등은 여전히 번역 범위에 한계가 있습니다.

### 5. AI 제공업체, 사용량 및 프롬프트

V4.6 소스에는 Google Gemini, OpenAI, DeepSeek, Grok, GLM, Alibaba Cloud(Bailian), OpenRouter, DeepL, 사용자 지정 OpenAI 호환 API, MiMo, Player2를 선택할 수 있는 옵션이 포함되어 있습니다. 실제 모델 및 기능은 각 서비스의 API와 설정에 따라 다릅니다.

- 일괄 번역, 분류 검토, 개별 항목 재시도 등 작업별로 모델과 API를 설정할 수 있습니다.
- 제공업체가 지원하는 경우 사고 모드(thinking)와 추가 번역 지시를 사용할 수 있습니다.
- 모의 실행에서 Token 사용량과 예산 여유분을 추정하지만 실제 사용량은 모델, 응답 및 재시도에 따라 달라집니다.
- 번역 대상 언어 옵션: 중국어 번체·간체, 일본어, 한국어, 러시아어, 우크라이나어, 영어, 프랑스어, 독일어, 스페인어, 이탈리아어, 폴란드어, 포르투갈어, 튀르키예어, 태국어. 이 목록은 모든 설정 UI의 현지화 또는 모든 제공업체의 검증이 완료되었다는 의미가 아닙니다.

### 6. 클라우드 번역, 백업 및 핫 리로드

- 클라우드 번역 다운로드, 업로드할 모드 선택, 미리보기 및 출처 표시를 지원합니다.
- 현재 클라우드 업로드 프로토콜은 **XML 번역만** 지원합니다. DLL 및 UI 가로채기 JSON 번역은 포함되지 않습니다.
- 수동 백업과 복원을 지원하며, 핫 리로드는 AI를 다시 호출하지 않고 유효한 번역을 재구성하고 적용합니다.
- 명확하게 존재하지 않는 이전 번역 대상 필드는 경고와 함께 건너뛰고 원본 번역 파일을 보존하며 다른 번역은 계속 로드합니다.
- 모드 및 XML／DLL 영역별로 분석 오류를 분리하며 일부 어셈블리 읽기 실패 시 분석이 불완전할 수 있음을 알립니다.
- 설정 레이아웃, 언어 설정 저장 순서, 작업대 로그, 초기화 흐름을 개선합니다.

## 🛠️ 빠른 시작

### 기존 버전 (현재 main)

1. 모드를 설치하고 활성화한 다음 게임 버전에 필요한 종속 모드를 구성합니다.
2. 옵션 → 모드 설정에서 AI Translation Network를 찾습니다.
3. 번역 대상 언어와 AI 제공업체를 선택합니다. 필요한 API 키, 모델 또는 사용자 지정 Base URL을 입력하고 연결을 테스트합니다.
4. 번역할 모드를 선택한 뒤 설치 버전의 UI에 따라 번역을 시작합니다.
5. 생성된 `!Translation_AI_Pack`을 활성화하고 로드 순서의 뒤쪽에 배치합니다. 지원 버전에서는 핫 리로드도 이용할 수 있습니다.

### V4.6 내부 테스트 / 개발 버전

1. 게임을 완전히 종료하고 데이터베이스, 번역, 작업 상태가 포함된 `Mods/!Translation_AI_Pack` 전체를 백업합니다.
2. 게임 버전에 맞는 전체 테스트 팩을 설치하고 ATC를 하나만 활성화합니다. 창작마당 버전과 테스트 버전을 동시에 활성화하지 마세요. Package ID: `Auto.AITranslation.Core`.
3. 모드 설정에서 번역 대상 언어, UI 번역 모드 및 API 설정을 확인합니다.
4. 번역 작업대에서 모드를 선택하고 분석합니다. 필요하면 모의 실행 후 AI 검토와 번역을 진행하거나 원클릭 번역을 이용합니다.
5. 번역 결과를 확인하고 수정한 뒤 핫 리로드합니다. 생성된 XML을 외부에서 수정했다면 번역 상태를 새로 고칩니다.

## ⚠️ 주의 사항

- 번역, 분석, 메모리 주입, 자동 UI 번역은 자원을 사용할 수 있습니다. 모드 및 문자열 수, 설정, API 속도에 따라 성능이 달라지므로 FPS／TPS에 영향이 없다고 보장할 수 없습니다.
- AI 번역에는 오류가 있을 수 있습니다. 고유명사와 복잡한 문맥은 수동 검토를 권장합니다.
- 클라우드 AI는 설정된 서비스에 텍스트를 전송하므로 인터넷 연결이 필요합니다. 로컬 모델은 외부 AI API 없이 번역할 수 있지만 클라우드 기능에는 네트워크가 필요합니다.
- API 키와 개인정보를 공개하지 마세요. 로그를 공유하기 전에 확인하고, 번역 팩 배포 시 원본 모드의 권리 및 라이선스를 준수하세요.
- 이번 V4.6에서는 1.5／1.6의 재빌드 및 실제 게임 검증을 진행하지 않았습니다. Windows 1.7 빌드 및 배치 기록은 있으나 기능, 화면 및 크로스 플랫폼 종합 검증은 아직 완료되지 않았습니다.

## 👨‍💻 소스 코드 및 개발

- 공유 C# 소스: [src/RimWorld-Auto-AI-Translation_Core/](src/RimWorld-Auto-AI-Translation_Core/)
- 프로젝트 파일: [RimWorld-Auto-AI-Translation_Core/](RimWorld-Auto-AI-Translation_Core/)
- 모드 리소스: [rimworld-mods/AI_TranslationCore/](rimworld-mods/AI_TranslationCore/)
- 현재 main: [프로젝트 구조 및 빌드 안내](PROJECT_STRUCTURE.md), [설계 노트](DESIGN_NOTES.md).

V4.6 개발 문서(PR #3 소스, 주로 중국어):

- [작업 흐름 및 데이터 구조](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/designs/v4-five-stage-independent-translation-workflow.md)
- [설계 문서 목록](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/designs/README.md)
- [V4.5 내부 베타 변경 기록](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/releases/v4.5-internal-beta-release-notes.md)
- [V4.6 내부 베타 변경 기록(10월 기준)](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/releases/v4.6-internal-beta-release-notes.md)
- [빌드 및 런타임 종속성 준비](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/standards/build-runtime-dependencies.md)

V4.6은 1.7 프로젝트와 SQLite 런타임 준비 스크립트를 추가합니다. 개발 PR은 소스, 언어 리소스 및 문서만 동기화하며 새로운 설치용 바이너리 패키지의 배포를 의미하지 않습니다.

## 🤝 피드백 및 기여

[Issue](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/issues) 또는 PR을 환영합니다. 오류를 제보할 때는 RimWorld 버전, ATC 버전, 문제가 발생한 모드, 재현 절차, 인증 정보를 제거한 로그를 제공해 주세요.

개발, 테스트, 번역에 참여한 모든 분과 V4.6의 작업 흐름 및 호환성 개선 등에 기여한 [@wsyzsfxq](https://github.com/wsyzsfxq)에게 감사드립니다.

이 모드는 AI의 도움을 받아 개발되며, 제작자는 기능 설계와 가차 없는 테스트를 담당합니다!

## 📜 라이선스

이 프로젝트는 GNU General Public License v3.0 ([GPL-3.0](LICENSE)) 라이선스를 유지합니다.
