using System;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace ClipSave
{
    internal sealed class RangeWindow
    {
        public readonly Window Window;
        internal int Start, End;

        readonly int total;
        readonly RadioButton custom;
        readonly TextBox from, to;
        readonly TextBlock hint;
        readonly Brush normal;
        static readonly Brush Error = new SolidColorBrush(Color.FromRgb(180, 55, 76));

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }

        internal RangeWindow(int loaded, int total)
        {
            this.total = total;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RangeWindow.xaml"))
                Window = (Window)XamlReader.Load(stream);
            var area = SystemParameters.WorkArea;
            double scale = Math.Min((area.Width - 10) / Window.Width, (area.Height - 10) / Window.Height);
            if (scale > 0 && scale < 1)
            {
                Window.Width *= scale;
                Window.Height *= scale;
            }

            loaded = Math.Max(0, loaded);
            Get<TextBlock>("Counts").Text = "已加载 " + loaded + " 条" + (total > 0 ? "  /  主页 " + total + " 条" : "");
            custom = Get<RadioButton>("CustomRange");
            from = Get<TextBox>("From");
            to = Get<TextBox>("To");
            hint = Get<TextBlock>("Hint");
            normal = hint.Foreground;
            int last = total > 0 ? total : (int)Math.Min(Int32.MaxValue, (long)loaded + 15);
            from.Text = Math.Min(last, (long)loaded + 1).ToString(CultureInfo.InvariantCulture);
            to.Text = last.ToString(CultureInfo.InvariantCulture);
            foreach (TextBox field in new[] { from, to })
            {
                field.GotKeyboardFocus += delegate { custom.IsChecked = true; };
                field.TextChanged += delegate { custom.IsChecked = true; Explain(); };
            }
            custom.Checked += delegate { Explain(); };
            Get<RadioButton>("AllRange").Checked += delegate { Explain(); };
            Get<Button>("Read").Click += delegate { Confirm(); };
            Get<Button>("Cancel").Click += delegate { Window.Close(); };
            Get<Button>("CloseRange").Click += delegate { Window.Close(); };
            Window.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key == Key.Escape) { e.Handled = true; Window.Close(); }
            };
            Explain();
        }

        void Explain()
        {
            hint.Foreground = normal;
            hint.Text = (custom.IsChecked == true
                ? "范围含首尾两条。读取时，拾映会先翻过起始序号之前的作品。"
                : "拾映会按主页顺序逐页读取作品列表。")
                + "\n已有勾选会保留，新作品需手动勾选。读取列表不会下载作品。";
        }

        void Warn(string message)
        {
            hint.Foreground = Error;
            hint.Text = message;
        }

        bool Number(TextBox field, out int value)
        {
            var digits = field.Text.Trim().ToCharArray();
            for (int i = 0; i < digits.Length; i++)
                if (digits[i] >= '０' && digits[i] <= '９') digits[i] = (char)('0' + digits[i] - '０');
            return Int32.TryParse(new string(digits), NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value >= 1 && (total <= 0 || value <= total);
        }

        void Confirm()
        {
            int first = 1, last = Int32.MaxValue;
            if (custom.IsChecked == true)
            {
                TextBox invalid = !Number(from, out first) ? from : !Number(to, out last) ? to : null;
                if (invalid != null)
                {
                    invalid.Focus();
                    invalid.SelectAll();
                    Warn(total > 0 ? "请输入 1 到 " + total + " 之间的整数。" : "请输入从 1 开始的整数序号。");
                    return;
                }
                if (last < first)
                {
                    to.Focus();
                    to.SelectAll();
                    Warn("结束序号不能小于起始序号。");
                    return;
                }
            }
            Start = first;
            End = last;
            Window.DialogResult = true;
        }
    }
}
