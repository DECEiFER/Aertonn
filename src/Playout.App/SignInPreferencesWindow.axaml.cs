using Avalonia.Controls;
using Playout.Engine;
using Playout.Library;

namespace Playout.App;

public partial class SignInPreferencesWindow : Window
{
    sealed record Choice(SintonizaUser? Account, string Label)
    {
        public override string ToString() => Label;
    }

    public SignInPreferencesWindow() => InitializeComponent();

    internal static async Task<bool> ShowFor(Window owner, SignInPreferences signIn, SintonizaUser current, long station)
    {
        var users = await Task.Run(() => signIn.Accounts(station));
        return await new SignInPreferencesWindow(signIn, current, station, users).ShowDialog<bool>(owner);
    }

    SignInPreferencesWindow(SignInPreferences signIn, SintonizaUser current, long station, List<SintonizaUser> users) : this()
    {
        Localization.Apply(this);
        Title = L.F("Sign-in preferences for {0}", AppInfo.Name);
        CurrentAccount.Text = L.F("Signed in as {0}", current.Name);
        var saved = signIn.Read();
        var none = new Choice(null, L.T("No default account"));
        var accounts = new List<Choice> { none };
        accounts.AddRange(users.Select(account => new Choice(account, account.Name)));
        AccountBox.ItemsSource = accounts;
        void SetAutomatic()
        {
            var picked = (AccountBox.SelectedItem as Choice)?.Account;
            bool enabled = picked != null && saved?.UserId == picked.Id && saved.Token != null;
            AutomaticBox.IsChecked = enabled;
            AutomaticBox.IsEnabled = picked != null;
        }
        AccountBox.SelectionChanged += (_, _) => SetAutomatic();
        AccountBox.SelectedItem = accounts.FirstOrDefault(c => c.Account?.Id == saved?.UserId) ?? none;
        SetAutomatic();
        CancelButton.Click += (_, _) => Close();
        bool saving = false;
        Closing += (_, e) => { if (saving) e.Cancel = true; };
        SaveButton.Click += async (_, _) =>
        {
            var account = (AccountBox.SelectedItem as Choice)?.Account;
            bool automatic = account != null && AutomaticBox.IsChecked == true;
            string? password = null;
            if (automatic && (saved?.UserId != account?.Id || saved?.Token == null))
            {
                password = await Dialogs.AskText(this, L.T("Enable automatic sign-in"), L.F("Enter the password for {0}.", account!.Name),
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
                    AutomaticBox.IsEnabled = account != null;
                }
            }
        };
    }
}
