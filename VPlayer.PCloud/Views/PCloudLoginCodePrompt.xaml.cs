using System.Windows.Controls;
using VCore.Standard.Modularity.Interfaces;

namespace VPlayer.PCloud.Views
{
  public partial class PCloudLoginCodePrompt : UserControl, IView
  {
    public PCloudLoginCodePrompt()
    {
      InitializeComponent();
      Loaded += (s, e) => CodeBox.Focus();
    }
  }
}
