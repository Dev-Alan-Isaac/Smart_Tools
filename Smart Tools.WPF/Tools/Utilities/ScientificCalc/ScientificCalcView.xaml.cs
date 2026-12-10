using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Scientific Calculator - UI only. Evaluating is <see cref="ScientificMath"/>.</summary>
    public partial class ScientificCalcView : UserControl
    {
        public sealed record HistoryItem(string Expression, string ResultText, string Value);

        private readonly ObservableCollection<HistoryItem> _history = new();
        private AngleUnit _unit = AngleUnit.Degrees;
        private double _ans, _memory;
        private double? _x;   // set by typing "x=59"
        private bool _loadingHistory;

        // label, text inserted (null = special action), action id when special
        private static readonly (string Label, string Insert, string? Action)[] Keys =
        {
            ("sin", "sin(", null), ("cos", "cos(", null), ("tan", "tan(", null), ("sin⁻¹", "asin(", null), ("cos⁻¹", "acos(", null), ("tan⁻¹", "atan(", null),
            ("ln", "ln(", null), ("log", "log(", null), ("eˣ", "exp(", null), ("√", "sqrt(", null), ("∛", "cbrt(", null), ("|x|", "abs(", null),
            ("π", "pi", null), ("e", "e", null), ("x²", "^2", null), ("xʸ", "^", null), ("n!", "!", null), ("1/x", "^-1", null),
            ("(", "(", null), (")", ")", null), ("%", "%", null), ("nCr", "nCr(", null), ("nPr", "nPr(", null), ("mod", "mod(", null),
            ("7", "7", null), ("8", "8", null), ("9", "9", null), ("÷", "÷", null), ("C", "", "clear"), ("⌫", "", "back"),
            ("4", "4", null), ("5", "5", null), ("6", "6", null), ("×", "×", null), ("MC", "", "mc"), ("MR", "", "mr"),
            ("1", "1", null), ("2", "2", null), ("3", "3", null), ("−", "−", null), ("M+", "", "mplus"), ("M−", "", "mminus"),
            ("0", "0", null), (".", ".", null), (",", ",", null), ("Ans", "ans", null), ("+", "+", null), ("=", "", "equals"),
        };

        public ScientificCalcView()
        {
            InitializeComponent();
            ListHistory.ItemsSource = _history;
            BuildPad();
            Loaded += (_, _) => Dispatcher.BeginInvoke(() => TxtExpr.Focus(), System.Windows.Threading.DispatcherPriority.Input);
            PreviewTextInput += Page_TextInput;
            PreviewKeyDown += Page_KeyDown;
            System.Windows.DataObject.AddPastingHandler(TxtExpr, TxtExpr_Pasting);
        }

        private void BuildPad()
        {
            foreach (var (label, insert, action) in Keys)
            {
                var b = new Button { Content = label, MinHeight = 38, Margin = new Thickness(3), Padding = new Thickness(0), FontSize = 15, Focusable = false, Tag = (insert, action) };
                bool digit = label.Length == 1 && (char.IsDigit(label[0]) || label[0] == '.');
                b.SetResourceReference(StyleProperty, action == "equals" ? "AccentPrimaryButtonStyle" : "NeutralIconButtonStyle");
                if (digit) b.FontWeight = FontWeights.SemiBold;
                // the accent style centres its button; "=" must fill its cell like the other keys
                b.VerticalAlignment = VerticalAlignment.Stretch;
                b.Click += Key_Click;
                Pad.Children.Add(b);
            }
        }

        private void Key_Click(object sender, RoutedEventArgs e)
        {
            var (insert, action) = ((string, string?))((Button)sender).Tag;
            switch (action)
            {
                case null: Insert(insert); break;
                case "clear": TxtExpr.Text = ""; break;
                case "back": Backspace(); break;
                case "equals": Commit(); break;
                case "mc": _memory = 0; UpdateMemory(); break;
                case "mr": Insert(ScientificMath.Format(_memory)); break;
                case "mplus": ChangeMemory(1); break;
                case "mminus": ChangeMemory(-1); break;
            }
            TxtExpr.Focus();
        }

        private void Insert(string text)
        {
            TxtExpr.SelectedText = text;
            TxtExpr.CaretIndex = TxtExpr.SelectionStart + TxtExpr.SelectionLength;
            TxtExpr.SelectionLength = 0;
        }

        private void Backspace()
        {
            if (TxtExpr.SelectionLength > 0) { TxtExpr.SelectedText = ""; return; }
            int c = TxtExpr.CaretIndex;
            if (c == 0) return;
            TxtExpr.Text = TxtExpr.Text.Remove(c - 1, 1);
            TxtExpr.CaretIndex = c - 1;
        }

        private void ChangeMemory(int sign)
        {
            var r = ScientificMath.Evaluate(TxtExpr.Text, _unit, _ans, _x);
            if (!r.Ok) return;
            _memory += sign * r.Value;
            UpdateMemory();
        }

        private void UpdateMemory()
        {
            PillMemory.Visibility = _memory != 0 ? Visibility.Visible : Visibility.Collapsed;
            TxtMemory.Text = "M = " + ScientificMath.Format(_memory);
        }

        private void Angle_Click(object sender, RoutedEventArgs e)
        {
            _unit = (string)((RadioButton)sender).Tag == "Radians" ? AngleUnit.Radians : AngleUnit.Degrees;
            Preview();
            TxtExpr.Focus();
        }

        private void TxtExpr_TextChanged(object sender, TextChangedEventArgs e) => Preview();

        /// <summary>The answer under the expression while you type, once it is a complete expression.</summary>
        private void Preview()
        {
            if (TxtResult == null) return;
            bool assigning = ScientificMath.TryAssignment(TxtExpr.Text, out string value);
            var r = ScientificMath.Evaluate(assigning ? value : TxtExpr.Text, _unit, _ans, _x);
            // a lone x without a value is the start of "x=..."
            if (r.Error == CalcError.Empty || (r.Error == CalcError.NoVariable && TxtExpr.Text.Trim().Length == 1)) { TxtResult.Text = ""; return; }
            if (r.Ok)
            {
                TxtResult.Text = (assigning ? "x = " : "= ") + ScientificMath.Format(r.Value);
                TxtResult.SetResourceReference(ForegroundProperty, "AccentColor");
            }
            else if (r.Error is CalcError.Syntax) TxtResult.Text = "";   // still being typed
            else
            {
                TxtResult.Text = ErrorText(r.Error);
                TxtResult.SetResourceReference(ForegroundProperty, "StatusErrorFg");
            }
        }

        private void Commit()
        {
            string expr = TxtExpr.Text.Trim();
            bool assigning = ScientificMath.TryAssignment(expr, out string value);
            var r = ScientificMath.Evaluate(assigning ? value : expr, _unit, _ans, _x);
            if (r.Error == CalcError.Empty) return;
            if (!r.Ok)
            {
                TxtResult.Text = ErrorText(r.Error);
                TxtResult.SetResourceReference(ForegroundProperty, "StatusErrorFg");
                return;
            }
            string text = ScientificMath.Format(r.Value);
            _ans = r.Value;
            string shown = (assigning ? "x = " : "= ") + text;
            _history.Insert(0, new HistoryItem(expr, shown, text));
            while (_history.Count > 50) _history.RemoveAt(_history.Count - 1);
            TxtNoHistory.Visibility = Visibility.Collapsed;
            if (!assigning)
            {
                TxtExpr.Text = text;
                TxtExpr.CaretIndex = text.Length;
                return;
            }
            // keep x and start on an empty line, ready for "x^2"
            _x = r.Value;
            PillX.Visibility = Visibility.Visible;
            TxtX.Text = shown;
            TxtExpr.Text = "";
            TxtResult.Text = shown;
            TxtResult.SetResourceReference(ForegroundProperty, "AccentColor");
        }

        private static string ErrorText(CalcError e) => e switch
        {
            CalcError.DivideByZero => Loc.T("Str_SciCalc_ErrDivZero", "Cannot divide by zero"),
            CalcError.Domain => Loc.T("Str_SciCalc_ErrDomain", "Not defined for that number"),
            CalcError.Overflow => Loc.T("Str_SciCalc_ErrOverflow", "The number is too big"),
            CalcError.NoVariable => Loc.T("Str_SciCalc_ErrNoX", "Give x a value first, like x=5"),
            _ => Loc.T("Str_SciCalc_ErrSyntax", "Check the expression"),
        };

        /// <summary>Number, symbol and x keys of the real keyboard (and the numpad) type into the expression, wherever the focus is.
        /// Other letters are ignored.</summary>
        private void Page_TextInput(object sender, TextCompositionEventArgs e)
        {
            if (e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
            // one at a time: a dead key such as ^ can arrive together with the next character
            foreach (char c in e.Text)
            {
                if (!ScientificMath.IsTypable(c)) continue;
                if (c != '=') Insert(c switch { '*' => "×", '/' => "÷", '-' => "−", 'X' => "x", _ => c.ToString() });
                else if (TxtExpr.Text.Trim() == "x") Insert("=");   // "x=" gives x a value
                else Commit();
            }
            TxtExpr.Focus();
            e.Handled = true;
        }

        private void TxtExpr_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetData(System.Windows.DataFormats.UnicodeText) is not string s || !ScientificMath.CanPaste(s)) e.CancelCommand();
        }

        private void Page_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Commit();
            else if (e.Key == Key.Escape && TxtExpr.Text.Length > 0) TxtExpr.Text = "";
            else if (e.Key == Key.Back && !TxtExpr.IsKeyboardFocused) Backspace();   // the box handles its own
            else return;
            TxtExpr.Focus();
            e.Handled = true;
        }

        private void ListHistory_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingHistory || ListHistory.SelectedItem is not HistoryItem h) return;
            _loadingHistory = true;
            TxtExpr.Text = h.Expression;
            TxtExpr.CaretIndex = h.Expression.Length;
            ListHistory.SelectedItem = null;
            _loadingHistory = false;
            TxtExpr.Focus();
        }

        /// <summary>History is off until asked for; the calculator then uses the whole page.</summary>
        private void ChkHistory_Click(object sender, RoutedEventArgs e)
        {
            bool on = ChkHistory.IsChecked == true;
            HistoryCard.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            GapColumn.Width = new GridLength(on ? 14 : 0);
            HistoryColumn.Width = on ? new GridLength(300) : new GridLength(0);
            TxtExpr.Focus();
        }

        private void BtnClearHistory_Click(object sender, RoutedEventArgs e)
        {
            _history.Clear();
            TxtNoHistory.Visibility = Visibility.Visible;
        }
    }
}
