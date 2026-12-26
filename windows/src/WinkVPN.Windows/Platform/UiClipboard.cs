using System.Runtime.InteropServices;
using Clipboard = System.Windows.Clipboard;

namespace WinkVPN.Windows.Platform;

public static class UiClipboard
{
    /// <summary>
    /// Safely copies text to the Windows clipboard with brief retries to survive transient
    /// CLIPBRD_E_CANT_OPEN locks held by RDP, clipboard history, or browsers.
    /// </summary>
    public static bool TryCopy(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        for (var i = 0; i < 4; i++)
        {
            try
            {
                Clipboard.SetDataObject(text, false);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(35);
            }
            catch
            {
                return false;
            }
        }
        return false;
    }
}
