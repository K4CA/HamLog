using System.Windows;
using System.Windows.Controls;

namespace HamLog.App.Infrastructure;

/// <summary>Allows a PasswordBox to participate in MVVM data binding.</summary>
/// <remarks>
/// Set <c>Attach="True"</c> together with <c>BoundPassword</c>. The PasswordChanged
/// subscription must not depend on the bound value changing, because an initial value
/// equal to the property default never raises the changed callback.
/// </remarks>
public static class PasswordBoxAssistant
{
    public static readonly DependencyProperty AttachProperty = DependencyProperty.RegisterAttached(
        "Attach",
        typeof(bool),
        typeof(PasswordBoxAssistant),
        new PropertyMetadata(false, OnAttachChanged));

    public static readonly DependencyProperty BoundPasswordProperty = DependencyProperty.RegisterAttached(
        "BoundPassword",
        typeof(string),
        typeof(PasswordBoxAssistant),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundPasswordChanged));

    private static readonly DependencyProperty UpdatingPasswordProperty = DependencyProperty.RegisterAttached(
        "UpdatingPassword",
        typeof(bool),
        typeof(PasswordBoxAssistant),
        new PropertyMetadata(false));

    public static bool GetAttach(DependencyObject element) =>
        (bool)element.GetValue(AttachProperty);

    public static void SetAttach(DependencyObject element, bool value) =>
        element.SetValue(AttachProperty, value);

    public static string GetBoundPassword(DependencyObject element) =>
        (string)element.GetValue(BoundPasswordProperty);

    public static void SetBoundPassword(DependencyObject element, string value) =>
        element.SetValue(BoundPasswordProperty, value);

    private static void OnAttachChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box) return;

        if (e.OldValue is true)
        {
            box.PasswordChanged -= OnPasswordChanged;
        }

        if (e.NewValue is true)
        {
            box.PasswordChanged += OnPasswordChanged;

            var bound = GetBoundPassword(box) ?? string.Empty;
            if (box.Password != bound)
            {
                box.Password = bound;
            }
        }
    }

    private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box) return;
        if (GetUpdatingPassword(box)) return;

        var password = e.NewValue as string ?? string.Empty;
        if (box.Password == password) return;

        box.PasswordChanged -= OnPasswordChanged;
        box.Password = password;
        if (GetAttach(box))
        {
            box.PasswordChanged += OnPasswordChanged;
        }
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not PasswordBox box) return;

        SetUpdatingPassword(box, true);
        SetBoundPassword(box, box.Password);
        SetUpdatingPassword(box, false);
    }

    private static bool GetUpdatingPassword(DependencyObject element) =>
        (bool)element.GetValue(UpdatingPasswordProperty);

    private static void SetUpdatingPassword(DependencyObject element, bool value) =>
        element.SetValue(UpdatingPasswordProperty, value);
}
