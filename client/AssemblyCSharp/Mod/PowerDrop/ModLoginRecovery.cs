#nullable disable
using System;
using System.Text.RegularExpressions;

namespace AutoGiamSM.ClientMod
{
    internal enum NoticeActionKind
    {
        None = 0,
        CaptchaPause = 1,
        FatalAuth = 2,
        RetryBackoff = 3
    }

    internal sealed class NoticeClassification
    {
        public NoticeActionKind Action;
        public string StatusCode = string.Empty;
        public string StatusPrefix = string.Empty;
        public long DelayMs;
        public bool ForceCloseSession;
    }

    internal static class ModLoginRecovery
    {
        public static NoticeClassification ClassifyNotice(string text)
        {
            NoticeClassification res = new NoticeClassification();
            if (string.IsNullOrEmpty(text)) return res;

            string lower = text.ToLowerInvariant();
            if (lower.Contains("captcha") || lower.Contains("mã xác nhận") || lower.Contains("ma xac nhan"))
            {
                res.Action = NoticeActionKind.CaptchaPause;
                res.StatusCode = "CAPTCHA_PAUSED";
                res.StatusPrefix = "Phát hiện CAPTCHA — tạm dừng chờ xử lý thủ công";
                return res;
            }

            string[] authErrs = new string[]
            {
                "sai tài khoản", "sai mật khẩu", "tài khoản hoặc mật khẩu",
                "không chính xác", "bị khóa", "tài khoản đã khóa", "cấm"
            };
            for (int i = 0; i < authErrs.Length; i++)
            {
                if (lower.Contains(authErrs[i]))
                {
                    res.Action = NoticeActionKind.FatalAuth;
                    res.StatusCode = "FATAL_AUTH";
                    res.StatusPrefix = "Lỗi tài khoản: " + text;
                    return res;
                }
            }

            if (lower.Contains("bảo trì") || lower.Contains("nâng cấp") || lower.Contains("bao tri"))
            {
                res.Action = NoticeActionKind.RetryBackoff;
                res.StatusCode = "MAINTENANCE_WAIT";
                res.StatusPrefix = "Máy chủ bảo trì — chờ vào lại";
                res.DelayMs = 20000L;
                res.ForceCloseSession = true;
                return res;
            }

            if (lower.Contains("nơi khác") || lower.Contains("noi khac") ||
                lower.Contains("đang đăng nhập") || lower.Contains("dang dang nhap"))
            {
                res.Action = NoticeActionKind.RetryBackoff;
                res.StatusCode = "RELOGIN_WAIT";
                res.StatusPrefix = "Tài khoản đang online nơi khác — chờ vào lại";
                res.DelayMs = 12000L;
                res.ForceCloseSession = true;
                return res;
            }

            if (lower.Contains("mất kết nối") || lower.Contains("mat ket noi") ||
                lower.Contains("không thể kết nối") || lower.Contains("khong the ket noi") ||
                lower.Contains("hết phiên") || lower.Contains("đăng nhập lại"))
            {
                res.Action = NoticeActionKind.RetryBackoff;
                res.StatusCode = "DISCONNECTED_WAIT";
                res.StatusPrefix = "Mất kết nối — chờ vào lại";
                res.DelayMs = 5000L;
                res.ForceCloseSession = true;
                return res;
            }

            if (lower.Contains("giây") || lower.Contains("chờ") || lower.Contains("đợi") || lower.Contains("quá tải"))
            {
                Match m = Regex.Match(text, @"\d+");
                int sec = 6;
                int parsed;
                if (m.Success && int.TryParse(m.Value, out parsed) && parsed > 0 && parsed <= 600)
                {
                    sec = parsed;
                }
                res.Action = NoticeActionKind.RetryBackoff;
                res.StatusCode = "COOLDOWN_WAIT";
                res.StatusPrefix = "Chờ hồi đăng nhập";
                res.DelayMs = (sec + 2) * 1000L;
                res.ForceCloseSession = false;
                return res;
            }

            return res;
        }

        public static void CloseSessionsAndDismissDlg()
        {
            Session_ME.gI().close();
            Session_ME2.gI().close();
            GameCanvas.endDlg();
        }

        public static void SwitchCleanToLoginScr()
        {
            if (GameCanvas.loginScr == null)
            {
                GameCanvas.loginScr = new LoginScr();
            }
            if (GameCanvas.instance != null)
            {
                GameCanvas.instance.doResetToLoginScr(GameCanvas.loginScr);
            }
        }
    }
}
