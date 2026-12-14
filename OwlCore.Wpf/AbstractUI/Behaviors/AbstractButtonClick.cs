using System.Windows;
using System.Windows.Controls.Primitives;
using OwlCore.AbstractUI.Models;
using OwlCore.AbstractUI.ViewModels;

namespace OwlCore.Wpf.AbstractUI.Behaviors
{
    /// <summary>
    /// Clicks the <see cref="AbstractButton"/> behind a WPF button.
    /// </summary>
    /// <remarks>
    /// <see cref="AbstractButtonViewModel.ClickCommand"/> is a field, not a property,
    /// so WPF can't bind <c>Command</c> to it and the button would do nothing.
    /// </remarks>
    public static class AbstractButtonClick
    {
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(AbstractButtonClick), new PropertyMetadata(false, OnIsEnabledChanged));

        public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);

        public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ButtonBase button)
                return;

            button.Click -= OnClick;
            if (e.NewValue is true)
                button.Click += OnClick;
        }

        private static void OnClick(object sender, RoutedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is AbstractButtonViewModel { Model: AbstractButton model })
                model.Click();
        }
    }
}
