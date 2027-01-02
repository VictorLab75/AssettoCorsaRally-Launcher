namespace AcrLauncher.Setup;

/// <summary>
/// What the setup says when Windows' Smart App Control is on: it blocks programs that are neither signed nor known to
/// Microsoft, and the launcher isn't signed (GitHub issue 8: it blocked System.Private.CoreLib.dll, so nothing opened and
/// nothing said why). The setup's other texts are in English; these are in Windows' language, one of the launcher's ten.
/// </summary>
static class SmartAppControl
{
    /// <summary>Where Windows keeps its state (HKLM, readable by everyone): 0 off, 1 on, 2 evaluating (blocks nothing).</summary>
    public const string Key = @"SYSTEM\CurrentControlSet\Control\CI\Policy", Value = "VerifiedAndReputablePolicyState";

    public static bool IsOn(object? state) => state is int and 1;

    /// <summary>Asked before anything is installed.</summary>
    public static string Before(string app, int langId) { var t = For(langId); return string.Format($"{t.On}\n\n{t.Off}\n\n{t.Ask}", app); }

    /// <summary>Said at the end, instead of "Start it now?", when the installed launcher couldn't run.</summary>
    public static string Blocked(string app, int langId) { var t = For(langId); return string.Format($"{t.Stopped}\n\n{t.Off}", app); }

    public static IEnumerable<int> Languages => Texts.Keys;

    sealed record Text(string On, string Off, string Ask, string Stopped);

    // a Windows language id: the low 10 bits are the language, whatever the country
    static Text For(int langId) => Texts.TryGetValue(langId & 0x3FF, out var t) ? t : Texts[0];

    static readonly Dictionary<int, Text> Texts = new()
    {
        [0] = new( // en
            "Smart App Control is active on this PC. It can stop {0} from opening, because {0} isn't code-signed yet.",
            "Windows has no exception for a single app: if {0} is blocked, it only runs with Smart App Control turned off (Windows Security > App & browser control). That lowers the protection of the whole PC, and some PCs can't turn it back on without resetting Windows. Setup doesn't change this setting.",
            "Install anyway?",
            "{0} is installed, but it couldn't start. Smart App Control is on and has most likely blocked it."),
        [0x07] = new( // de
            "Smart App Control (Intelligente App-Steuerung) ist auf diesem PC eingeschaltet. Es kann verhindern, dass {0} startet, weil {0} noch nicht digital signiert ist.",
            "Windows kennt keine Ausnahme für einzelne Apps: Wird {0} blockiert, läuft es nur, wenn Smart App Control ausgeschaltet ist (Windows-Sicherheit > App- & Browsersteuerung). Das verringert den Schutz des ganzen PCs, und auf manchen PCs lässt es sich nur nach dem Zurücksetzen von Windows wieder einschalten. Das Setup ändert diese Einstellung nicht.",
            "Trotzdem installieren?",
            "{0} ist installiert, konnte aber nicht starten. Smart App Control ist eingeschaltet und hat es höchstwahrscheinlich blockiert."),
        [0x0a] = new( // es
            "Smart App Control (Control inteligente de aplicaciones) está activado en este PC. Puede impedir que {0} se abra, porque {0} todavía no está firmado digitalmente.",
            "Windows no permite excepciones para una sola aplicación: si {0} se bloquea, solo funciona con Smart App Control desactivado (Seguridad de Windows > Control de aplicaciones y navegador). Eso reduce la protección de todo el PC, y en algunos PC no se puede volver a activar sin restablecer Windows. El instalador no cambia este ajuste.",
            "¿Instalar de todos modos?",
            "{0} está instalado, pero no ha podido iniciarse. Smart App Control está activado y lo más probable es que lo haya bloqueado."),
        [0x0c] = new( // fr
            "Smart App Control (Contrôle intelligent des applications) est activé sur ce PC. Il peut empêcher {0} de s'ouvrir, car {0} n'est pas encore signé numériquement.",
            "Windows ne permet pas d'exception pour une seule application : si {0} est bloqué, il ne fonctionne qu'avec Smart App Control désactivé (Sécurité Windows > Contrôle des applications et du navigateur). Cela réduit la protection de tout le PC, et certains PC ne peuvent pas le réactiver sans réinitialiser Windows. L'installateur ne modifie pas ce réglage.",
            "Installer quand même ?",
            "{0} est installé, mais il n'a pas pu démarrer. Smart App Control est activé et l'a très probablement bloqué."),
        [0x10] = new( // it
            "Smart App Control (Controllo intelligente delle app) è attivo su questo PC. Può impedire l'apertura di {0}, perché {0} non è ancora firmato digitalmente.",
            "Windows non permette eccezioni per una singola app: se {0} viene bloccato, funziona solo con Smart App Control disattivato (Sicurezza di Windows > Controllo delle app e del browser). Questo riduce la protezione di tutto il PC, e su alcuni PC non si può riattivare senza reimpostare Windows. L'installer non cambia questa impostazione.",
            "Installare comunque?",
            "{0} è installato, ma non è riuscito ad avviarsi. Smart App Control è attivo e molto probabilmente lo ha bloccato."),
        [0x11] = new( // ja
            "このPCではスマート アプリ コントロール (Smart App Control) がオンになっています。{0} にはまだデジタル署名がないため、起動がブロックされることがあります。",
            "Windowsではアプリごとの例外を設定できません。{0} がブロックされた場合は、スマート アプリ コントロールをオフにしないと動作しません（Windows セキュリティ > アプリとブラウザー コントロール）。オフにするとPC全体の保護が弱まり、PCによってはWindowsをリセットしないとオンに戻せません。このインストーラーは設定を変更しません。",
            "それでもインストールしますか？",
            "{0} はインストールされましたが、起動できませんでした。スマート アプリ コントロールがオンになっており、ブロックされた可能性が高いです。"),
        [0x15] = new( // pl
            "Na tym komputerze włączona jest funkcja Smart App Control (Inteligentna kontrola aplikacji). Może ona uniemożliwić otwarcie {0}, ponieważ {0} nie ma jeszcze podpisu cyfrowego.",
            "Windows nie pozwala na wyjątek dla jednej aplikacji: jeśli {0} zostanie zablokowany, zadziała tylko po wyłączeniu Smart App Control (Zabezpieczenia Windows > Kontrola aplikacji i przeglądarki). Zmniejsza to ochronę całego komputera, a na niektórych komputerach nie da się jej ponownie włączyć bez resetowania systemu Windows. Instalator nie zmienia tego ustawienia.",
            "Zainstalować mimo to?",
            "{0} jest zainstalowany, ale nie udało się go uruchomić. Funkcja Smart App Control jest włączona i najprawdopodobniej go zablokowała."),
        [0x16] = new( // pt
            "O Smart App Control (Controle Inteligente de Aplicativos) está ativado neste PC. Ele pode impedir que o {0} abra, porque o {0} ainda não tem assinatura digital.",
            "O Windows não permite exceção para um único aplicativo: se o {0} for bloqueado, ele só funciona com o Smart App Control desativado (Segurança do Windows > Controle de aplicativos e do navegador). Isso reduz a proteção do PC inteiro, e em alguns PCs não é possível reativá-lo sem restaurar o Windows. O instalador não altera essa configuração.",
            "Instalar mesmo assim?",
            "O {0} está instalado, mas não conseguiu iniciar. O Smart App Control está ativado e muito provavelmente o bloqueou."),
        [0x19] = new( // ru
            "На этом компьютере включено интеллектуальное управление приложениями (Smart App Control). Оно может помешать запуску {0}, потому что у {0} пока нет цифровой подписи.",
            "В Windows нельзя сделать исключение для одного приложения: если {0} заблокирован, он работает только при отключённом Smart App Control (Безопасность Windows > Управление приложениями и браузером). Это снижает защиту всего компьютера, а на некоторых компьютерах включить его снова можно только после сброса Windows. Установщик не меняет эту настройку.",
            "Всё равно установить?",
            "{0} установлен, но не смог запуститься. Smart App Control включён и, скорее всего, заблокировал его."),
        [0x04] = new( // zh
            "此电脑已开启智能应用控制 (Smart App Control)。由于 {0} 尚未进行代码签名，它可能会阻止 {0} 打开。",
            "Windows 不支持为单个应用设置例外：如果 {0} 被阻止，只有关闭智能应用控制后才能运行（Windows 安全中心 > 应用和浏览器控制）。这会降低整台电脑的保护，而且部分电脑需要重置 Windows 才能重新开启。安装程序不会更改此设置。",
            "仍要安装吗？",
            "{0} 已安装，但无法启动。智能应用控制已开启，很可能是它阻止了启动。"),
    };
}
