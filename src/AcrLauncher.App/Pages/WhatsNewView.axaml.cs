namespace AcrLauncher.App;

public partial class WhatsNewView : Page
{
    public WhatsNewView()
    {
        InitializeComponent();
        Loaded += (_, _) => (DataContext as MainViewModel)?.WhatsNew.MarkSeen();
    }
}
