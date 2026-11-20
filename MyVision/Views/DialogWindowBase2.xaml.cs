using Prism.Services.Dialogs;
using System.Windows;

namespace MyVision.Views
{
    public partial class DialogWindowBase2 : Window, IDialogWindow
    {
        public IDialogResult Result { get; set; }

        public DialogWindowBase2()
        {
            InitializeComponent();
            Closing += (_, e) =>
            {
                e.Cancel = true;
                Hide();
            };
        }
    }
}
