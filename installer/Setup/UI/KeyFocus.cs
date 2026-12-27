using System.Windows;
using System.Windows.Input;

namespace Watted.Setup.UI
{
    /// <summary>
    /// Obwódka fokusu tylko przy obsłudze klawiaturą (Tab, strzałki). Po kliknięciu myszą element też dostaje fokus,
    /// ale obwódka wtedy tylko przeszkadza - np. odznaczony kafelek wyglądał na podświetlony.
    /// Szablony używają wyzwalacza <c>ui:KeyFocus.Visible</c> zamiast IsKeyboardFocused.
    /// </summary>
    public static class KeyFocus
    {
        public static readonly DependencyProperty VisibleProperty = DependencyProperty.RegisterAttached(
            "Visible", typeof(bool), typeof(KeyFocus), new PropertyMetadata(false));

        public static bool GetVisible(DependencyObject d) => (bool)d.GetValue(VisibleProperty);
        public static void SetVisible(DependencyObject d, bool v) => d.SetValue(VisibleProperty, v);

        private static bool _ready;

        public static void Init()
        {
            if (_ready) return;
            _ready = true;
            EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGot), true);
            EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnLost), true);
            EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler(OnMouse), true);
            EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnKey), true);
        }

        private static void OnGot(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (!ReferenceEquals(sender, e.NewFocus) || !(e.NewFocus is DependencyObject d)) return;
            d.SetValue(VisibleProperty, InputManager.Current.MostRecentInputDevice is KeyboardDevice);
        }

        private static void OnLost(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (ReferenceEquals(sender, e.OldFocus) && e.OldFocus is DependencyObject d) d.ClearValue(VisibleProperty);
        }

        // kliknięcie chowa obwódkę; Tab / strzałka pokazuje ją na elemencie, który ma fokus
        private static void OnMouse(object sender, MouseButtonEventArgs e)
        {
            if (Keyboard.FocusedElement is DependencyObject d) d.ClearValue(VisibleProperty);
        }

        private static void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Tab || e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Space)
                if (Keyboard.FocusedElement is DependencyObject d) d.SetValue(VisibleProperty, true);
        }
    }
}
