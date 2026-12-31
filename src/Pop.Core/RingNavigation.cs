namespace Pop.Core;

/// 圆盘和「更多」始终使用原始格号，不按可用项或当前可见数量重新编号。
public static class RingNavigation
{
    /// 点击模式始终等待点击；长按模式仅在圆心松开并启用保持时等待点击。
    public static bool KeepAfterRelease(bool clickMode, bool keepOnCenter, int? selected) => clickMode || keepOnCenter && selected is null;

    public static int? NumberIndex(int virtualKey, int count)
    {
        var index = virtualKey switch
        {
            >= 0x31 and <= 0x39 => virtualKey - 0x31,
            >= 0x61 and <= 0x69 => virtualKey - 0x61,
            0x30 or 0x60 => 9,
            0xBD => 10, // VK_OEM_MINUS
            0xBB => 11, // VK_OEM_PLUS，美式键盘上的等号
            _ => -1,
        };
        return index >= 0 && index < count ? index : null;
    }

    public static string KeyLabel(int index) => "1234567890-="[index].ToString();

    public static int Move(int? current, int direction, int count, Func<int, bool>? available = null)
    {
        if (count <= 0) return 0;
        var step = direction < 0 ? -1 : 1;
        var first = ((current ?? (step < 0 ? 0 : -1)) + step + count) % count;
        if (available is null) return first;
        var index = first;
        for (var n = 0; n < count; n++)
        {
            if (available(index)) return index;
            index = (index + step + count) % count;
        }
        // 全部不可用时允许逐格查看原因。
        return first;
    }

    public static string UnavailableHint(PopAction action, ClassifiedContent content)
    {
        if ((action.Requires & content.Kinds) != 0) return "当前内容用不了";
        var kind = action.Requires switch
        {
            ContentKind.Text or ContentKind.ChineseText => "文字",
            ContentKind.ForeignText => "外文",
            ContentKind.Url or (ContentKind.Url | ContentKind.Email | ContentKind.Files) => "链接",
            ContentKind.Files => "路径",
            ContentKind.Email => "邮箱",
            ContentKind.Json => "JSON",
            ContentKind.Number => "数字",
            ContentKind.Measurement => "带单位的数",
            ContentKind.Color => "颜色值",
            ContentKind.Math => "算式",
            ContentKind.Word => "一个词",
            ContentKind.Timestamp => "时间戳",
            ContentKind.DateTime or (ContentKind.DateTime | ContentKind.Timestamp) => "日期",
            _ => "内容",
        };
        return "先选中" + kind;
    }
}
