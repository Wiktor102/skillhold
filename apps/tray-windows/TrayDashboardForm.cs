namespace Skillhold.Tray;

internal sealed class TrayDashboardForm : Form
{
    private readonly Label _stateLabel = new();
    private readonly Label _detailsLabel = new();
    private readonly Label _notificationLabel = new();
    private readonly Button _openDashboardButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();
    private readonly Action _openDashboard;
    private readonly Action _refresh;
    private readonly Action _close;

    public TrayDashboardForm(Action openDashboard, Action refresh, Action close)
    {
        _openDashboard = openDashboard;
        _refresh = refresh;
        _close = close;
        Text = "Skillhold";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(420, 240);
        MaximumSize = new Size(720, 420);
        ClientSize = new Size(520, 300);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        ShowInTaskbar = true;

        var heading = new Label
        {
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Location = new Point(24, 22),
            Text = "Skillhold",
        };
        _stateLabel.AutoSize = true;
        _stateLabel.Font = new Font(Font, FontStyle.Bold);
        _stateLabel.Location = new Point(24, 68);
        _stateLabel.Text = "Checking background sync…";

        _detailsLabel.AutoSize = false;
        _detailsLabel.Location = new Point(24, 98);
        _detailsLabel.Size = new Size(460, 60);
        _detailsLabel.MaximumSize = new Size(460, 70);

        _notificationLabel.AutoSize = false;
        _notificationLabel.Location = new Point(24, 166);
        _notificationLabel.Size = new Size(460, 50);
        _notificationLabel.ForeColor = SystemColors.GrayText;

        _openDashboardButton.AutoSize = true;
        _openDashboardButton.Location = new Point(24, 232);
        _openDashboardButton.Text = "Open dashboard";
        _openDashboardButton.Click += (_, _) => _openDashboard();

        _refreshButton.AutoSize = true;
        _refreshButton.Location = new Point(166, 232);
        _refreshButton.Text = "Refresh";
        _refreshButton.Click += (_, _) => _refresh();

        _closeButton.AutoSize = true;
        _closeButton.Location = new Point(260, 232);
        _closeButton.Text = "Close window";
        _closeButton.Click += (_, _) => _close();

        Controls.AddRange([
            heading,
            _stateLabel,
            _detailsLabel,
            _notificationLabel,
            _openDashboardButton,
            _refreshButton,
            _closeButton,
        ]);
        AcceptButton = _openDashboardButton;
        CancelButton = _closeButton;
    }

    public void SetAgentStatus(AgentStatusSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        _stateLabel.Text = snapshot.State switch
        {
            "connected" => "Background sync connected",
            "offline" => "Background sync offline",
            "unpaired" => "This computer is not paired",
            _ => "Background sync needs attention",
        };
        _stateLabel.ForeColor = snapshot.State switch
        {
            "connected" => Color.FromArgb(20, 120, 65),
            "unpaired" => Color.FromArgb(160, 95, 0),
            _ => Color.FromArgb(170, 45, 35),
        };
        _detailsLabel.Text = snapshot.Details;
    }

    public void SetNotificationStatus(string status)
    {
        if (!IsDisposed)
        {
            _notificationLabel.Text = status;
        }
    }
}
