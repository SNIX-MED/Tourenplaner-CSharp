using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Tourenplaner.CSharp.App.Views.Dialogs;

internal static class TimeTextInput
{
    public static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox textBox) return;
        var value = BuildTextAfterInsertion(textBox, e.Text);
        if (value.Length == 2 && value.All(char.IsDigit) && IsValidTimeInput(value))
        {
            SetTimeText(textBox, value + ":");
            e.Handled = true;
            return;
        }

        e.Handled = !IsValidTimeInput(value);
    }

    public static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox textBox || !e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText))
        {
            e.CancelCommand();
            return;
        }

        var pastedText = (e.SourceDataObject.GetData(DataFormats.UnicodeText) as string ?? string.Empty).Trim();
        if (pastedText.Length == 4 && pastedText.All(char.IsDigit))
        {
            pastedText = pastedText.Insert(2, ":");
        }

        var value = BuildTextAfterInsertion(textBox, pastedText);
        if (!IsValidTimeInput(value))
        {
            e.CancelCommand();
            return;
        }

        SetTimeText(textBox, value);
        e.CancelCommand();
    }

    private static void SetTimeText(TextBox textBox, string value)
    {
        textBox.Text = value;
        textBox.CaretIndex = value.Length;
    }

    private static string BuildTextAfterInsertion(TextBox textBox, string insertedText)
    {
        var current = textBox.Text ?? string.Empty;
        return current.Remove(textBox.SelectionStart, textBox.SelectionLength)
            .Insert(textBox.SelectionStart, insertedText);
    }

    private static bool IsValidTimeInput(string value)
    {
        if (value.Length > 5) return false;
        for (var index = 0; index < value.Length; index++)
        {
            if (index == 2)
            {
                if (value[index] != ':') return false;
            }
            else if (!char.IsDigit(value[index]))
            {
                return false;
            }
        }

        if (value.Length >= 1 && value[0] > '2') return false;
        if (value.Length >= 2 && value[0] == '2' && value[1] > '3') return false;
        if (value.Length >= 4 && value[3] > '5') return false;
        return true;
    }

}
