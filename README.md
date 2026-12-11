# NekoManga (=^･ω･^=)

[English](README.en.md)

흑백 만화를 번역·식자하고, 검열을 지우고, 채색까지 해 주는 Windows 앱이에요.
이미지를 끌어다 놓고 버튼 하나만 누르면 돼요.

## 기능

- 💬 **번역 + 식자** — 일본어·중국어 말풍선을 읽어 번역하고, 원문을 지운 자리에 다시 써넣어요.
  - 번역기: Google(무료) · DeepL · DeepSeek · Grok
  - 용어집으로 이름 같은 고정 표현을 맞춰요. DeepSeek·Grok은 번역 지침(호칭·말투)과 화 전체 검수도 돼요.
- 🙈 **검열 제거** — 막대·모자이크를 찾아 지워요. 지우기 전에 찾은 자리를 직접 고칠 수 있어요.
  - 복원 방식: 기본(빠름) · 재생성(SDXL) · 커스텀 ComfyUI 워크플로
  - 재생성은 반투명한 검은 검열을 걷어 내고 그 아래 그림을 살려 써요.
- 🎨 **자동 채색** — 흑백 원고를 컬러로 바꿔요. 컬러 표지를 넣으면 캐릭터 색을 표지에 맞춰요.

검열 제거와 번역을 같이 켜면 검열을 먼저 지우고, 번역·식자는 검열을 지운 그림에서 해요. 번역이 실패해도 검열 제거 결과는 저장돼요.

## 설치

[최신 버전](https://github.com/TTOGEARII/NekoManga/releases/latest)에서 `NekoManga-win-Setup.exe`를 받아 실행하세요.

- 처음 켜면 뜨는 준비 창에서 **✦ 준비 시작!** 을 누르면 필요한 AI 모델을 받아요(약 0.8GB).
  그래픽카드가 되면 재생성용 엔진(약 12GB)도 받고, 채색을 쓰려면 **채색도 설치**(약 5GB)를 켜 두세요.
- AI 엔진은 앱이 알아서 켜고 꺼요. 새 버전이 나오면 앱이 알려 주고 버튼 한 번으로 업데이트돼요.

**설치 파일이 실행되지 않을 때** — 코드 서명이 없어서 막힐 수 있어요.

- "Windows의 PC 보호" 창이 뜨면 [추가 정보] → [실행]을 누르세요.
- 아무 창도 안 뜨면 백신(V3 등)이 붙잡았을 수 있어요. 작업 관리자에서 `NekoManga-win-Setup.exe`를 끝내고, 백신에서 이 파일을 허용한 뒤 다시 실행하세요.

### PC 사양

| | 최소 (번역·식자·검열 제거) | 권장 (채색·재생성까지) |
|---|---|---|
| OS | Windows 10 64비트 | Windows 10/11 64비트 |
| RAM | 8GB | 32GB |
| GPU | 없어도 돼요 | NVIDIA RTX 20 이상 또는 AMD RX 6000 이상(Windows 11), VRAM 8GB 이상 |
| 디스크 | 2GB | 25GB |

설치할 때 PC를 점검해서 드라이버·런타임이 모자라면 받을 곳을 알려줘요. GTX 10 이하도 돌지만 느려요.

## 사용법

1. 만화 이미지나 폴더를 창에 끌어다 놓아요.
2. 쓸 기능을 켜고 **✦ 시작!** 을 눌러요.
3. 검열이 잡힌 장만 **검토 대기**로 남아요. 더블클릭해 빨간 곳(지울 곳)을 고치고 **✔ 검열 제거 시작**을 누르세요. 고치지 않고 한꺼번에 보내려면 **대기 중 전부 진행**을 누르세요.
4. 결과는 원고 폴더 안의 `폴더명_neko`에 저장돼요.

결과는 **🔍 결과 보기·수정**에서 고쳐요.

- 🙈 **검열 지우기** — 마스크를 브러시·지우개로 고치고 **지우기**를 누르면 그 장만 검열을 다시 지우고 식자해요(번역은 다시 안 해요).
- 💬 **식자** — 풍선을 골라 글·위치·크기·글꼴을 고쳐요.
- 🖌 **손질** — 남은 글을 브러시·복제 도장·채우기로 직접 지워요. 손질은 따로 저장돼 다시 렌더링해도 남아요.
- 여러 장의 번역은 메인 창 **📑 번역 표**로 CSV를 내보내 고친 뒤 다시 들여와요. 풍선 밖 효과음은 빼고 내보낼 수 있어요.

번역 언어(한국어·영어)·번역기·글꼴은 **⚙ 설정**에서, 화면 언어(한국어·English·日本語)는 **⚙ 설정 → ℹ 정보**에서 골라요.

## ComfyUI를 쓰는 분께

**⚙ 설정 → ⚙ 엔진 → 🌐 ComfyUI 화면 열기**로 앱의 ComfyUI를 열 수 있어요.
**Export (API)** 로 저장한 워크플로를 검열 제거·채색에 끼울 수 있어요 — LoadImage 하나(검열 제거면 알파 = 마스크)와 SaveImage 하나면 돼요.

## 고마운 프로젝트

- 글자 읽기: [manga-ocr-nar-small](https://huggingface.co/muscgab/manga-ocr-nar-small) — **모델 가중치는 CC BY-NC-SA 4.0(비영리)** 이에요. NekoManga는 비영리 개인 프로젝트라 그 조건대로 바꾸지 않고 모델 릴리스에 다시 올려 두었어요(라이선스·고지 포함).
  상업적으로 쓰려면 **⚙ 설정 → 💬 번역 → 글자 읽기 엔진**에서 [Hayai OCR](https://huggingface.co/JustANormalTinkerer/hayai-ocr-v2.7-supernova)(Apache-2.0)을 고르세요.
- 검열 감지·기본 복원: [Aletheia Lens](https://github.com/Cec1c/Aletheia-Lens)(GPL-3.0)의 처리 과정을 C#으로 옮기고 그 모델을 받아 써요.
  바탕이 된 [hent-AI](https://github.com/natethegreate/hent-AI) · [DeepCreamPy](https://github.com/cookieY/DeepCreamPy) · [Mask R-CNN](https://github.com/matterport/Mask_RCNN)에도 감사드려요.
- 무늬 위 글자 지우기: [OpenCV](https://github.com/opencv/opencv_contrib) xphoto 모듈의 shift-map 인페인팅을 C#으로 옮겨 써요(3-clause BSD).

- 중국어 글자 읽기: [PP-OCRv6_manga](https://huggingface.co/Kellenok/PP-OCRv6_manga)(Apache-2.0) — 원본 언어를 중국어로 고른 뒤 **⚙ 설정 → 📦 구성요소**에서 받아요(22MB).
## 라이선스

[GNU GPL v3](LICENSE). 앱이 받아 쓰는 모델과 서드파티 구성요소는 각자의 라이선스를 따라요.
