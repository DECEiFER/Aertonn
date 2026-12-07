using Avalonia.Controls;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

public partial class ProSignInWindow : Window
{
    sealed record Choice(SintonizaUser? Account, string Label)
    {
        public override string ToString() => Label;
    }

    public ProSignInWindow() => InitializeComponent();

    internal ProSignInWindow(ProSignIn signIn, SintonizaUser current) : this()
    {
        Localization.Apply(this);
        CurrentAccount.Text = L.F("Signed in as {0}", current.Name);
        var saved = signIn.Read();
        var none = new Choice(null, L.T("No default account"));
        var own = new Choice(current, current.Name);
        var accounts = new List<Choice> { none, own };
        if (saved != null && saved.UserId != current.Id)
            accounts.Add(new Choice(new SintonizaUser { Id = saved.UserId, Name = saved.Name }, saved.Name));
        AccountBox.ItemsSource = accounts;
        void SetAutomatic()
        {
            var picked = (AccountBox.SelectedItem as Choice)?.Account;
            bool enabled = picked != null && saved?.UserId == picked.Id && saved.Token != null;
            AutomaticBox.IsChecked = enabled;
            AutomaticBox.IsEnabled = enabled || picked?.Id == current.Id;
        }
        AccountBox.SelectionChanged += (_, _) => SetAutomatic();
        AccountBox.SelectedItem = accounts.FirstOrDefault(c => c.Account?.Id == saved?.UserId) ?? none;
        CancelButton.Click += (_, _) => Close();
        bool saving = false;
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        SaveButton.Click += async (_, _) =>
        {
            var account = (AccountBox.SelectedItem as Choice)?.Account;
            bool automatic = AutomaticBox.IsChecked == true;
            if (account == null) automatic = false;
            long station = CurrentStation.Id;
            string? password = null;
            if (automatic && (saved?.UserId != account?.Id || saved?.Token == null))
            {
                password = await Dialogs.AskText(this, L.T("Enable automatic sign-in"), L.T("Confirm your password."),
                    "", text => text.Length == 0 ? L.T("Enter your password.") : null, secret: true, action: L.T("Enable"));
                if (password == null) return;
            }
            saving = true;
            SaveButton.IsEnabled = CancelButton.IsEnabled = AccountBox.IsEnabled = AutomaticBox.IsEnabled = false;
            try
            {
                if (await Task.Run(() => signIn.Save(account, automatic, password, station)))
                {
                    saving = false;
                    Close(true);
                    return;
                }
                StatusText.Text = L.T("Automatic sign-in couldn't be enabled. Check your password and station access.");
            }
            catch (Exception ex) { StatusText.Text = L.F("Sign-in preferences couldn't be saved: {0}", ex.Message); }
            finally
            {
                if (saving)
                {
                    saving = false;
                    SaveButton.IsEnabled = CancelButton.IsEnabled = AccountBox.IsEnabled = true;
                    AutomaticBox.IsEnabled = account?.Id == current.Id || (saved?.UserId == account?.Id && saved?.Token != null);
                }
            }
        };
    }
}
