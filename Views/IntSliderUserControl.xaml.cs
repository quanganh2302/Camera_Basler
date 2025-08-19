using System;
using System.Windows;
using System.Windows.Controls;
using Basler.Pylon;

namespace Dynamic_Control_Camera_Basler.Views
{
    /// <summary>
    /// Interaction logic for IntSliderUserControl.xaml
    /// </summary>
    public partial class IntSliderUserControl : UserControl
    {
        private IIntegerParameter parameter;
        public IntSliderUserControl()
        {
            InitializeComponent();
            this.IsEnabled = false;
        }

        public IIntegerParameter Parameter
        {
            get => parameter;
            set
            {
                if (parameter != null)
                {
                    parameter.ParameterChanged -= ParameterChanged;
                }

                parameter = value;

                if (parameter != null)
                {
                    parameter.ParameterChanged += ParameterChanged;
                    labelName.Text = parameter.Advanced.GetPropertyOrDefault(AdvancedParameterAccessKey.DisplayName, parameter.Name);
                    UpdateValues();
                }
                else
                {
                    Reset();
                }
            }
        }
        private void ParameterChanged(object sender, EventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    UpdateValues();
                }
                catch
                {
                    Reset();
                }
            });
        }
        private void Reset()
        {
            this.IsEnabled = false;
        }

        private void UpdateValues()
        {
            if (parameter == null || !parameter.IsReadable)
            {
                Reset();
                return;
            }

            int min = checked((int)parameter.GetMinimum());
            int max = checked((int)parameter.GetMaximum());
            int val = checked((int)parameter.GetValue());
            int inc = checked((int)parameter.GetIncrement());

            slider.Minimum = min;
            slider.Maximum = max;
            slider.SmallChange = inc;
            slider.TickFrequency = Math.Max((max - min) / 10, 1);
            slider.Value = val;

            this.IsEnabled = parameter.IsWritable;
        }
        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (parameter != null && parameter.IsWritable)
            {
                try
                {
                    int newVal = (int)Math.Round(e.NewValue);
                    parameter.TrySetValue(newVal, IntegerValueCorrection.Nearest);
                }
                catch
                {
                    // Ignore error
                }
            }
        }
    }
}
