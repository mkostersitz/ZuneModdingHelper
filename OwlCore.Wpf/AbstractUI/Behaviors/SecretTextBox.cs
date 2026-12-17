using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using OwlCore.AbstractUI.ViewModels;

namespace OwlCore.Wpf.AbstractUI.Behaviors
{
    /// <summary>
    /// Lets an <see cref="OwlCore.AbstractUI.Models.AbstractTextBox"/> hold a secret, such as a password.
    /// A text box whose ID ends with <see cref="SecretIdSuffix"/> is shown as a <see cref="PasswordBox"/>.
    /// </summary>
    public static class SecretTextBox
    {
        /// <summary>
        /// Text boxes whose ID ends with this suffix are masked.
        /// </summary>
        public const string SecretIdSuffix = "_secret";

        public static bool IsSecretId(string? id) =>
            id is not null && id.EndsWith(SecretIdSuffix, StringComparison.OrdinalIgnoreCase);

        public static readonly DependencyProperty BindToViewModelProperty = DependencyProperty.RegisterAttached(
            "BindToViewModel", typeof(bool), typeof(SecretTextBox), new PropertyMetadata(false, OnBindToViewModelChanged));

        public static bool GetBindToViewModel(DependencyObject obj) => (bool)obj.GetValue(BindToViewModelProperty);

        public static void SetBindToViewModel(DependencyObject obj, bool value) => obj.SetValue(BindToViewModelProperty, value);

        private static void OnBindToViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not PasswordBox box)
                return;

            box.PasswordChanged -= OnPasswordChanged;
            box.DataContextChanged -= OnDataContextChanged;
            if (e.NewValue is true)
            {
                box.PasswordChanged += OnPasswordChanged;
                box.DataContextChanged += OnDataContextChanged;
                CopyFromViewModel(box);
            }
        }

        private static void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => CopyFromViewModel((PasswordBox)sender);

        private static void CopyFromViewModel(PasswordBox box)
        {
            if (box.DataContext is AbstractTextBoxViewModel vm && box.Password != (vm.Value ?? string.Empty))
                box.Password = vm.Value ?? string.Empty;
        }

        private static void OnPasswordChanged(object sender, RoutedEventArgs e)
        {
            var box = (PasswordBox)sender;
            if (box.DataContext is not AbstractTextBoxViewModel vm || vm.Value == box.Password)
                return;

            vm.Value = box.Password;
            vm.SaveValue();
        }
    }

    /// <summary>
    /// Converts an AbstractUI element ID to <see cref="Visibility.Visible"/> when it names a secret
    /// (see <see cref="SecretTextBox.IsSecretId"/>). Pass "invert" as the parameter for the opposite.
    /// </summary>
    public sealed class SecretIdToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool secret = SecretTextBox.IsSecretId(value as string);
            if (parameter is string p && p.Equals("invert", StringComparison.OrdinalIgnoreCase))
                secret = !secret;
            return secret ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
