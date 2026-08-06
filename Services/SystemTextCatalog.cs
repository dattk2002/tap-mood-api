namespace TapMood.Api.Services;

public static class SystemTextCatalog
{
    public static (string Title, string Body) Notification(
        string type,
        string? language)
    {
        var vi = string.Equals(language, "vi", StringComparison.OrdinalIgnoreCase);
        return (type, vi) switch
        {
            ("invite", true) => ("Bạn có lời mời mới", "Một nhóm đang chờ bạn tham gia."),
            ("invite", false) => ("You have a new invitation", "A group is waiting for you to join."),
            ("member_check_in", true) => ("Có thành viên vừa check-in", "Mở TapMood để xem khoảnh khắc mới nhất."),
            ("member_check_in", false) => ("A member just checked in", "Open TapMood to see their latest moment."),
            ("mood_sync_complete", true) => ("MoodSync đã hoàn tất", "Bản tóm tắt cảm xúc của nhóm đã sẵn sàng."),
            ("mood_sync_complete", false) => ("MoodSync is ready", "Your group mood summary is ready to view."),
            ("check_in_reminder", true) => ("Đến giờ check-in", "Hãy chia sẻ cảm xúc hiện tại của bạn."),
            ("check_in_reminder", false) => ("Time to check in", "Share how you are feeling right now."),
            _ when vi => ("Thông báo mới", "Mở TapMood để xem chi tiết."),
            _ => ("New notification", "Open TapMood to view the details.")
        };
    }
}
