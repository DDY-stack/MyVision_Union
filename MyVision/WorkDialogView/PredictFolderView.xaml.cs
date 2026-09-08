using System.Windows;
using System.Windows.Controls;

namespace MyVision.WorkDialogView
{
    public partial class PredictFolderView : UserControl
    {
        public PredictFolderView()
        {
            InitializeComponent();
            Loaded += (_, _) =>
            {
                var window = Window.GetWindow(this);
                if (window == null)
                    return;
                window.Topmost = true;
                window.Activate();
            };
        }
    }
}
