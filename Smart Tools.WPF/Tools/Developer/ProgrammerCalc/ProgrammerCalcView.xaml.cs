using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Border = System.Windows.Controls.Border;
using TextBox = System.Windows.Controls.TextBox;
using RadioButton = System.Windows.Controls.RadioButton;
using Button = System.Windows.Controls.Button;
using ColumnDefinition = System.Windows.Controls.ColumnDefinition;
using Grid = System.Windows.Controls.Grid;
using UserControl = System.Windows.Controls.UserControl;

namespace Smart_Tools.WPF.Views
{
    /// <summary>Programmer Calculator - UI only. All the maths (parsing, signed reading, shifts, wrap) is in <see cref="ProgrammerMath"/>.</summary>
    public partial class ProgrammerCalcView : UserControl
    {
        private ulong _value;
        private int _bits = 64;
        private bool _signed = true, _updating;
        private readonly List<ToggleButton> _bitButtons = new();

        public ProgrammerCalcView()
        {
            InitializeComponent();
            BuildBits();
            Refresh(null);
        }

        private TextBox[] Fields => new[] { TxtHex, TxtDec, TxtOct, TxtBin };

        private void Word_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded && TxtHex == null) return;
            _bits = int.Parse((string)((RadioButton)sender).Tag);
            _value = ProgrammerMath.Wrap(_value, _bits);
            BuildBits();
            Refresh(null);
        }

        private void Signed_Click(object sender, RoutedEventArgs e)
        {
            _signed = ChkSigned.IsChecked == true;
            Refresh(null);
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            _value = 0;
            TxtHistory.Text = Loc.T("Str_ProgCalc_ResultHint", "The result of an operation appears here.");
            Refresh(null);
        }

        private void Field_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_updating) return;
            var box = (TextBox)sender;
            int radix = int.Parse((string)box.Tag);
            if (string.IsNullOrWhiteSpace(box.Text)) { _value = 0; Refresh(box); return; }
            var parsed = ProgrammerMath.Parse(box.Text, radix, _bits);
            if (parsed == null)
            {
                TxtProblem.Text = Loc.F("Str_ProgCalc_Bad", "That is not a valid {0} number for {1} bits.", radix switch { 16 => "hex", 8 => "octal", 2 => "binary", _ => "decimal" }, _bits);
                return;
            }
            _value = parsed.Value;
            Refresh(box);
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            int radix = int.Parse((string)((FrameworkElement)sender).Tag);
            try { System.Windows.Clipboard.SetText(ProgrammerMath.Format(_value, radix, _bits, _signed).Replace(" ", "")); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }

        private void Op_Click(object sender, RoutedEventArgs e)
        {
            var op = Enum.Parse<BitOp>((string)((FrameworkElement)sender).Tag);
            ulong b = 0;
            if (op != BitOp.Not)
            {
                var parsed = ProgrammerMath.ParseAuto(TxtOperand.Text, _bits);
                if (parsed == null) { TxtProblem.Text = Loc.T("Str_ProgCalc_BadOperand", "The operand is not a number that fits (use 255, 0xFF or 0b1010)."); return; }
                b = parsed.Value;
            }
            ulong a = _value;
            var result = ProgrammerMath.Apply(op, a, b, _bits, _signed);
            if (result == null) { TxtProblem.Text = Loc.T("Str_ProgCalc_DivZero", "Cannot divide by zero."); return; }
            _value = result.Value;
            string sym = ((Button)sender).Content?.ToString() ?? op.ToString();
            string shown(ulong v) => ProgrammerMath.Format(v, _signed ? 10 : 10, _bits, _signed);
            TxtHistory.Text = (op == BitOp.Not ? $"{sym} {shown(a)}" : $"{shown(a)} {sym} {shown(b)}") + $" = {shown(_value)}   (0x{ProgrammerMath.Format(_value, 16, _bits, false).Replace(" ", "")})";
            Refresh(null);
        }

        private void BuildBits()
        {
            BitRows.Children.Clear();
            _bitButtons.Clear();
            // rows of 16 bits stretched across the card (a gap every 4), highest first; the bit number sits under each button
            int perRow = Math.Min(_bits, 16);
            for (int rowStart = _bits - 1; rowStart >= 0; rowStart -= 16)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                int column = 0;
                for (int n = 0; n < perRow; n++)
                {
                    int i = rowStart - n;
                    if (n > 0 && n % 4 == 0) { row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) }); column++; }
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    var cell = new StackPanel { Margin = new Thickness(2, 0, 2, 0) };
                    var toggle = new ToggleButton { Height = 34, Content = "0", Tag = i, FontSize = 15, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), Padding = new Thickness(0) };
                    toggle.SetResourceReference(StyleProperty, "PcBitStyle");
                    toggle.Click += Bit_Click;
                    toggle.ToolTip = Loc.F("Str_ProgCalc_BitTip", "Bit {0}", i);
                    var num = new TextBlock { Text = i.ToString(), FontSize = 10.5, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
                    num.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                    cell.Children.Add(toggle);
                    cell.Children.Add(num);
                    Grid.SetColumn(cell, column++);
                    row.Children.Add(cell);
                    _bitButtons.Add(toggle);
                }
                BitRows.Children.Add(row);
            }
        }

        private void Bit_Click(object sender, RoutedEventArgs e)
        {
            var t = (ToggleButton)sender;
            _value = ProgrammerMath.SetBit(_value, (int)t.Tag, t.IsChecked == true, _bits);
            Refresh(null);
        }

        /// <summary>Shows the value everywhere except in the box the user is typing in.</summary>
        private void Refresh(TextBox? source)
        {
            if (TxtHex == null) return;
            _updating = true;
            try
            {
                foreach (var box in Fields)
                {
                    if (ReferenceEquals(box, source)) continue;
                    int radix = int.Parse((string)box.Tag);
                    box.Text = ProgrammerMath.Format(_value, radix, _bits, _signed);
                }
                foreach (var t in _bitButtons)
                {
                    bool on = ProgrammerMath.GetBit(_value, (int)t.Tag);
                    t.IsChecked = on;
                    t.Content = on ? "1" : "0";
                }
                TxtProblem.Text = string.Empty;
                TxtBitInfo.Text = Loc.F("Str_ProgCalc_BitInfo", "{0} of {1} bits set", ProgrammerMath.PopCount(_value, _bits), _bits);
            }
            finally { _updating = false; }
        }
    }
}
