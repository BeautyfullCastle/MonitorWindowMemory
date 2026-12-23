# MonitorWindowMemory

모니터 연결 구성별로 창 위치를 기억했다가, 같은 구성으로 돌아오면 자동으로 되돌리는 Windows용 백그라운드 스크립트입니다.

모니터가 꺼지거나 연결이 잠깐 끊기면 Windows가 창을 남은 모니터로 몰아넣습니다. 이 스크립트는 모니터가 다시 잡힌 뒤 창을 원래 모니터, 위치, 크기로 옮깁니다.

## 요구 사항

- Windows 10 1809 이상 또는 Windows 11
- Windows PowerShell 5.1 (Windows에 기본 포함)

Windows 11 환경에서만 테스트했습니다.

## 설치

1. [Releases](https://github.com/BeautyfullCastle/MonitorWindowMemory/releases/latest)에서 zip을 받아 계속 둘 폴더에 풉니다. 작업 스케줄러가 이 경로를 참조하므로, 폴더를 옮기면 설치 명령을 다시 실행해야 합니다.
2. 그 폴더에서 다음 명령을 실행합니다.

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-MonitorWindowMemory.ps1
```

작업 스케줄러에 `MonitorWindowMemory` 작업이 등록되고 바로 실행됩니다. 이후 로그인, 절전 복귀, 잠금 해제 때 실행되며, 이미 실행 중이면 새 인스턴스는 뜨지 않습니다.

## 제거

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-MonitorWindowMemory.ps1 -Uninstall
```

상태 파일과 로그는 `%LOCALAPPDATA%\MonitorWindowMemory`에 남습니다. 필요 없으면 폴더를 직접 삭제합니다.

## 동작 방식

- 5초마다 현재 모니터 구성의 창 배치를 저장합니다. 최대화, 최소화 상태도 함께 저장합니다.
- 디스플레이 변경이나 절전 복귀를 감지하면 저장을 멈추고 2초, 6초, 12초 뒤에 복구를 시도합니다.
- 모니터 구성은 각 모니터의 좌표, 해상도, 주 모니터 여부로 구분합니다.

## 제한 사항

- 같은 로그인 세션에서 계속 떠 있는 창만 복구합니다. 재부팅하거나 앱을 다시 실행하면 새 창이므로 대상이 아닙니다.
- 관리자 권한으로 실행된 창은 옮기지 못합니다.
- 모니터 끊김과 재연결은 실제 환경에서 확인했습니다. 시스템 절전 복귀는 처리 코드가 있지만 실제 환경에서 확인하지 못했습니다.

## 파일

| 파일 | 역할 |
|---|---|
| `MonitorWindowMemory.ps1` | 저장과 복구 일정을 관리하는 본체 |
| `MonitorWindowMemory.cs` | Win32 API 호출. 본체와 같은 폴더에 있어야 함 |
| `Install-MonitorWindowMemory.ps1` | 작업 스케줄러 등록과 제거 |

문제가 생기면 `%LOCALAPPDATA%\MonitorWindowMemory\log.txt`를 확인합니다.

## 라이선스

[MIT](LICENSE)
