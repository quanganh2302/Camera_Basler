using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

namespace Dynamic_Control_Camera_Basler.Views
{
    /// <summary>
    /// Interaction logic for ControlAxis.xaml
    /// </summary>
    public partial class ControlAxis : UserControl
    {
        public ControlAxis()
        {
            InitializeComponent();
        }
        public Button UpButton => BtnUp;
        public Button RightButton => BtnRight;
        public Button DownButton => BtnDown;
        public Button LeftButton => BtnLeft;
        public Button CenterButton => BtnCenter;

    }
}
