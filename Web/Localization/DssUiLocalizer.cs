using Microsoft.AspNetCore.Http;

namespace SupplierSelectionDSS.Web.Localization;

public static class DssUiLocalizer
{
    public const string LanguageCookieName = "SupplierSelectionDSS.Lang";

    private static readonly Dictionary<string, string> VietnameseStrings = new(StringComparer.Ordinal)
    {
        ["Dashboard"] = "Bảng điều khiển",
        ["Suppliers"] = "Nhà cung cấp",
        ["Product Groups"] = "Nhóm hàng hóa",
        ["Evaluation Criteria"] = "Tiêu chí đánh giá",
        ["Evaluation Batches"] = "Đợt đánh giá",
        ["Users"] = "Người dùng",
        ["Audit Logs"] = "Nhật ký kiểm toán",
        ["Sign Out"] = "Đăng xuất",
        ["Decision Workspace"] = "Không gian Ra quyết định",
        ["Home"] = "Trang chủ",
        ["Workflow Notifications"] = "Thông báo quy trình",
        ["Supplier Scoring"] = "Chấm điểm NCC",
        ["AHP Weights"] = "Trọng số AHP",
        ["TOPSIS Ranking"] = "Xếp hạng TOPSIS",
        ["Approval & Decision"] = "Phê duyệt & Kết quả",
        ["DSS Report"] = "Báo cáo DSS"
    };

    public static string GetLanguage(HttpContext? context)
    {
        if (context?.Request.Cookies.TryGetValue(LanguageCookieName, out var raw) == true &&
            string.Equals(raw?.Trim(), "vi", StringComparison.OrdinalIgnoreCase))
        {
            return "vi";
        }

        return "en";
    }

    public static string T(HttpContext? context, string englishText)
    {
        if (GetLanguage(context) == "vi" &&
            VietnameseStrings.TryGetValue(englishText, out var translated))
        {
            return translated;
        }

        return englishText;
    }
}
