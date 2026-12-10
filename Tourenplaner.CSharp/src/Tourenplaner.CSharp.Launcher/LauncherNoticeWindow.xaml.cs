using System.Windows;

namespace Tourenplaner.CSharp.Launcher;

public partial class LauncherNoticeWindow : Window
{
    public LauncherNoticeWindow(Window owner, string heading, string details)
    {
        InitializeComponent();
        Owner = owner;
        Heading.Text = heading;
        Details.Text = details;
    }
}
