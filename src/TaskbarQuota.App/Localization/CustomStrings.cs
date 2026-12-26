using System.Collections.Generic;

namespace TaskbarQuota.Localization;

// Keep fork-only translations separate from the upstream resource files.
internal static class CustomStrings
{
    internal static void AddTo(Dictionary<string, string> catalog, string locale)
    {
        bool ko = locale == "ko-KR";
        void Add(string key, string english, string korean)
            => catalog["Custom_" + key] = ko ? korean : english;

        Add("Lock", "Lock widgets to the left", "위젯을 왼쪽에 고정");
        Add("LockDescription", "Keep quota and tasks at the left edge of each taskbar, clear of Windows buttons. Turn off to restore your saved positions and allow dragging.",
            "Windows 버튼과 겹치지 않게 각 작업 표시줄 왼쪽에 사용량과 작업을 고정합니다. 끄면 저장된 위치로 돌아가며 위젯을 끌어 옮길 수 있습니다.");
        Add("QuotaPrimary", "Primary quota · Secondary tasks", "주 화면에 사용량 · 보조 화면에 작업");
        Add("TasksPrimary", "Primary tasks · Secondary quota", "주 화면에 작업 · 보조 화면에 사용량");
        if (ko)
            catalog["Settings_TaskbarScreens_Description"] = "사용량과 작업을 두 화면에 나눠 표시하거나 함께 표시할 화면을 선택하세요. 작업 표시줄이 하나면 둘 다 주 화면에 표시됩니다. 적응형 모드에서는 각 에이전트가 있는 화면을 따라갑니다.";
        Add("Claude", "Claude Remote Control", "Claude 원격 제어");
        Add("ClaudeDescription", "In Claude Desktop, open Code and group sessions by Status. Idle sessions stay in the activity list. A connection alone won't create a task.",
            "Claude Desktop의 Code 탭에서 세션을 상태별로 그룹화하세요. 활동이 확인된 세션은 유휴 상태가 되어도 잠시 목록에 남습니다. 연결만 된 세션은 표시되지 않습니다.");
        Add("ShowClaude", "Show Claude Remote Control sessions", "Claude 원격 제어 세션 표시");
        Add("OpenCode", "Open the Code sidebar in Claude Desktop.", "Claude Desktop에서 Code 사이드바를 여세요.");
        Add("Unreadable", "Cannot read the Claude Code sidebar.", "Claude Code 사이드바를 읽을 수 없습니다.");
        Add("Empty", "No recent activity. Keep Code grouped by Status.", "최근 활동이 없습니다. Code 세션을 상태별로 그룹화해 두세요.");
        Add("Waiting", "Waiting for Claude Desktop.", "Claude Desktop의 응답을 기다리는 중입니다.");
        Add("Count", "{0} {1}", "{1} {0}개");
        Add("Off", "Off", "꺼짐");
        Add("Enable", "Enable Claude and activity monitoring.", "Claude와 활동 모니터링을 켜세요.");
        Add("Retry", "Claude sign-in refresh temporarily unavailable. Retrying automatically.", "Claude 로그인 정보를 갱신할 수 없어 자동으로 다시 시도합니다.");
        Add("Title", "Remote · {0}", "원격 · {0}");
        Add("Provider", "{0} Remote", "{0} 원격");
        Add("Untitled", "Untitled session", "제목 없는 세션");
        Add("StartFailed", "Remote start failed", "원격 작업 시작 실패");
        Add("Received", "Response received", "응답 수신");
        Add("Approval", "Approval needed", "승인 필요");
        Add("Input", "Input needed", "입력 필요");
        Add("List", "Agent activity list", "에이전트 활동 목록");
        Add("Selected", "Selected agent activity. {0}", "선택한 에이전트 활동. {0}");
        Add("Minutes", "{0}m", "{0}분");
        Add("Hours", "{0}h", "{0}시간");
        Add("HoursMinutes", "{0}h {1}m", "{0}시간 {1}분");
        Add("Days", "{0}d", "{0}일");
    }
}
