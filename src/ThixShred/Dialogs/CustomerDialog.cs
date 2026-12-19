using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using ThixShred.Controls;
using ThixShred.Core.Business;
using ThixShred.Core.Models;

namespace ThixShred.Dialogs;

/// <summary>A customer whose disks are erased: what the certificate says about them.</summary>
public sealed class CustomerDialog : MatWindow
{
    private readonly string? _oldName;
    private readonly TextBox _name = FormFields.TextBox();
    private readonly TextBox _address = FormFields.TextBox(T("Straße, PLZ Ort", "Street, postcode city"));
    private readonly TextBox _contact = FormFields.TextBox();
    private readonly TextBox _phone = FormFields.TextBox();
    private readonly Button _save = PageLayout.Primary("check", T("Speichern", "Save"));
    private readonly StackPanel _form;

    public CustomerDialog(Party? customer = null)
    {
        _oldName = customer?.Name;
        Title = customer is null ? T("Neuer Kunde", "New customer") : T("Kunde bearbeiten", "Edit customer");
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        (_name.Text, _address.Text, _contact.Text, _phone.Text) = (customer?.Name, customer?.Address, customer?.Contact, customer?.Phone);
        foreach (var box in new[] { _name, _address, _contact, _phone })
        {
            box.MaxLength = 160;
        }

        _save.IsDefault = true;
        _save.Click += (_, _) => Save();
        var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true };
        cancel.Click += (_, _) => Close();
        _form = new StackPanel
        {
            Margin = new Thickness(24, 22),
            Children =
            {
                new TextBlock { Text = Title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 14) },
                FormFields.Field("Name", _name, "Name"),
                FormFields.Field(T("Adresse", "Address"), _address, "Address"),
                FormFields.Field(T("Ansprechpartner", "Contact"), _contact, "Contact"),
                FormFields.Field(T("Telefon", "Phone"), _phone, "Phone"),
                new ActionBar { Margin = new Thickness(0, 8, 0, 0), Children = { _save, cancel } },
            },
        };
        Content = _form;
        Opened += (_, _) => _name.Focus();
    }

    /// <summary>What was saved; null: the person canceled.</summary>
    public Party? Customer { get; private set; }

    public TextBox NameBox => _name;

    public TextBox AddressBox => _address;

    public Button SaveButton => _save;

    private void Save()
    {
        FormErrors.ShowError(_form, null, "");
        try
        {
            Customer = SettingsService.SaveCustomer(new Party(_name.Text ?? "", _address.Text ?? "", _contact.Text ?? "", _phone.Text ?? ""), _oldName);
            Close();
        }
        catch (BusinessException exception)
        {
            FormErrors.ShowError(_form, exception.Field, exception.Message);
        }
    }
}
