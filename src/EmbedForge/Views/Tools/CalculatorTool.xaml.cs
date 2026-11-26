using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace EmbedForge.Views.Tools;

public partial class CalculatorTool : UserControl
{
    public CalculatorTool()
    {
        InitializeComponent();
        UpdateMode();
    }

    void Mode_Changed(object sender, SelectionChangedEventArgs e) => UpdateMode();

    void UpdateMode()
    {
        if (ScientificPanel is null || ProgrammerPanel is null || ModeBox is null) return;
        bool scientific = ModeBox.SelectedIndex == 0;
        ScientificPanel.Visibility = scientific ? Visibility.Visible : Visibility.Collapsed;
        ProgrammerPanel.Visibility = scientific ? Visibility.Collapsed : Visibility.Visible;
    }

    void Key_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key }) return;

        if (key == "=")
        {
            Calculate();
            return;
        }

        if (key == "C")
        {
            ExpressionBox.Clear();
            ResultText.Text = "输入表达式后按 Enter 或点击 =";
            return;
        }

        int start = ExpressionBox.SelectionStart;
        int length = ExpressionBox.SelectionLength;
        if (key == "Back")
        {
            if (length == 0 && start > 0)
            {
                start--;
                length = 1;
                if (char.IsLowSurrogate(ExpressionBox.Text[start]) && start > 0)
                {
                    start--;
                    length++;
                }
            }
            ExpressionBox.Select(start, length);
            ExpressionBox.SelectedText = "";
        }
        else
        {
            ExpressionBox.Select(start, length);
            ExpressionBox.SelectedText = key;
        }
        ExpressionBox.Focus();
        ExpressionBox.CaretIndex = start + (key == "Back" ? 0 : key.Length);
    }

    void Expression_Changed(object sender, TextChangedEventArgs e)
    {
        if (ResultText != null) ResultText.Text = "";
    }

    void Expression_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return)
        {
            Calculate();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ExpressionBox.Clear();
            e.Handled = true;
        }
    }

    void Calculate()
    {
        try
        {
            double value = new ExpressionParser(ExpressionBox.Text, DegreesCheck.IsChecked == true).Parse();
            if (!double.IsFinite(value)) throw new FormatException("结果超出可表示范围");
            ResultText.Text = "= " + value.ToString("G15", CultureInfo.InvariantCulture);
        }
        catch (FormatException ex)
        {
            ResultText.Text = ex.Message;
        }
    }

    void ProgrammerCalculate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            int radix = ProgrammerBaseBox.SelectedIndex switch
            {
                1 => 16,
                2 => 8,
                3 => 2,
                _ => 10,
            };
            ulong a = ParseUnsigned(OperandABox.Text, radix);
            int operation = BitOperationBox.SelectedIndex;
            ulong value;
            if (operation == 3)
            {
                value = ~a;
            }
            else
            {
                ulong b = ParseUnsigned(OperandBBox.Text, radix);
                value = operation switch
                {
                    0 => a & b,
                    1 => a | b,
                    2 => a ^ b,
                    4 when b < 64 => a << (int)b,
                    5 when b < 64 => a >> (int)b,
                    4 or 5 => throw new FormatException("移位数必须在 0 到 63 之间"),
                    _ => throw new FormatException("请选择有效的位运算"),
                };
            }

            ProgrammerStatus.Text = "";
            ProgrammerResult.Text = "0x" + value.ToString("X", CultureInfo.InvariantCulture);
            DecimalResult.Text = value.ToString(CultureInfo.InvariantCulture);
            HexResult.Text = "0x" + value.ToString("X", CultureInfo.InvariantCulture);
            OctalResult.Text = "0o" + ToBase(value, 8);
            BinaryResult.Text = "0b" + ToBase(value, 2);
        }
        catch (FormatException ex)
        {
            ClearProgrammerResult(ex.Message);
        }
        catch (OverflowException)
        {
            ClearProgrammerResult("输入值超出 64 位无符号整数范围");
        }
    }

    void ClearProgrammerResult(string message)
    {
        ProgrammerStatus.Text = message;
        ProgrammerResult.Clear();
        DecimalResult.Text = HexResult.Text = OctalResult.Text = BinaryResult.Text = "";
    }

    static ulong ParseUnsigned(string input, int radix)
    {
        string text = input.Trim().Replace("_", "", StringComparison.Ordinal);
        if (text.Length == 0) throw new FormatException("请输入操作数");
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { radix = 16; text = text[2..]; }
        else if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) { radix = 2; text = text[2..]; }
        else if (text.StartsWith("0o", StringComparison.OrdinalIgnoreCase)) { radix = 8; text = text[2..]; }
        if (text.Length == 0) throw new FormatException("进制前缀后缺少数字");

        ulong value = 0;
        foreach (char c in text)
        {
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'z' => c - 'a' + 10,
                >= 'A' and <= 'Z' => c - 'A' + 10,
                _ => -1,
            };
            if (digit < 0 || digit >= radix) throw new FormatException($"“{c}”不是有效的 {radix} 进制数字");
            value = checked(value * (uint)radix + (uint)digit);
        }
        return value;
    }

    static string ToBase(ulong value, int radix)
    {
        const string digits = "0123456789ABCDEF";
        Span<char> buffer = stackalloc char[64];
        int index = buffer.Length;
        do
        {
            buffer[--index] = digits[(int)(value % (uint)radix)];
            value /= (uint)radix;
        } while (value > 0);
        return new string(buffer[index..]);
    }

    sealed class ExpressionParser(string expression, bool degrees)
    {
        readonly string _expression = expression;
        readonly bool _degrees = degrees;
        int _position;

        public double Parse()
        {
            double value = ParseExpression();
            SkipWhitespace();
            if (_position != _expression.Length) throw new FormatException($"无法识别的内容：{_expression[_position]}");
            return value;
        }

        double ParseExpression()
        {
            double value = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (Match('+')) value += ParseTerm();
                else if (Match('-')) value -= ParseTerm();
                else return value;
            }
        }

        double ParseTerm()
        {
            double value = ParseUnary();
            while (true)
            {
                SkipWhitespace();
                if (Match('*')) value *= ParseUnary();
                else if (Match('/'))
                {
                    double divisor = ParseUnary();
                    if (divisor == 0) throw new FormatException("不能除以零");
                    value /= divisor;
                }
                else return value;
            }
        }

        double ParseUnary()
        {
            SkipWhitespace();
            if (Match('+')) return ParseUnary();
            if (Match('-')) return -ParseUnary();
            return ParsePower();
        }

        double ParsePower()
        {
            double value = ParsePrimary();
            SkipWhitespace();
            if (Match('^')) value = Math.Pow(value, ParseUnary());
            return value;
        }

        double ParsePrimary()
        {
            SkipWhitespace();
            if (Match('('))
            {
                double nestedValue = ParseExpression();
                SkipWhitespace();
                if (!Match(')')) throw new FormatException("缺少右括号 )");
                return nestedValue;
            }
            if (_position < _expression.Length && char.IsLetter(_expression[_position]))
                return ParseIdentifier();
            return ParseNumber();
        }

        double ParseIdentifier()
        {
            int start = _position++;
            while (_position < _expression.Length && char.IsLetter(_expression[_position])) _position++;
            string name = _expression[start.._position].ToLowerInvariant();
            if (name == "pi") return Math.PI;
            if (name == "e") return Math.E;
            SkipWhitespace();
            if (!Match('(')) throw new FormatException($"未知常量或函数：{name}");
            double argument = ParseExpression();
            SkipWhitespace();
            if (!Match(')')) throw new FormatException("缺少右括号 )");
            double angle = _degrees ? argument * Math.PI / 180 : argument;
            return name switch
            {
                "sin" => Math.Sin(angle),
                "cos" => Math.Cos(angle),
                "tan" => Math.Tan(angle),
                "sqrt" when argument >= 0 => Math.Sqrt(argument),
                "sqrt" => throw new FormatException("sqrt 的参数不能为负数"),
                "ln" when argument > 0 => Math.Log(argument),
                "log" when argument > 0 => Math.Log10(argument),
                "ln" or "log" => throw new FormatException("对数的参数必须大于零"),
                "abs" => Math.Abs(argument),
                "exp" => Math.Exp(argument),
                _ => throw new FormatException($"不支持的函数：{name}"),
            };
        }

        double ParseNumber()
        {
            int start = _position;
            bool hasDigit = false;
            while (_position < _expression.Length && char.IsDigit(_expression[_position]))
            {
                hasDigit = true;
                _position++;
            }
            if (Match('.'))
            {
                while (_position < _expression.Length && char.IsDigit(_expression[_position]))
                {
                    hasDigit = true;
                    _position++;
                }
            }
            if (!hasDigit) throw new FormatException("请输入有效的数字或表达式");
            if (!double.TryParse(_expression.AsSpan(start, _position - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value))
                throw new FormatException("数字格式无效");
            return value;
        }

        bool Match(char expected)
        {
            if (_position >= _expression.Length || _expression[_position] != expected) return false;
            _position++;
            return true;
        }

        void SkipWhitespace()
        {
            while (_position < _expression.Length && char.IsWhiteSpace(_expression[_position])) _position++;
        }
    }
}
