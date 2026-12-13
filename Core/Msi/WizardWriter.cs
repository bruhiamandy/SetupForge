using System.Text;
using Forge.Wizard;

namespace Forge.Core.Msi;

internal sealed class WizardWriter(SetupUi settings, string projectFolder, InstallerLanguage language)
{
    private readonly List<object?[]> dialogs = [];
    private readonly List<object?[]> controls = [];
    private readonly List<object?[]> events = [];
    private readonly List<object?[]> conditions = [];
    private readonly List<object?[]> images = [];

    internal void Write(MsiDatabase database, string? maintenanceModule = null)
    {
        if (settings.BannerImage is { } banner)
            AddImage("BannerImage", banner);
        if (settings.DialogImage is { } artwork)
            AddImage("DialogImage", artwork);

        string next = settings.LicenseFile is null ? "Folder" : "License";
        Step("Welcome", language["welcome"], settings.WelcomeText ?? language["welcomeBody"],
            [("Next", language["next"]), ("Cancel", language["cancel"])], "Next", "Cancel", sideArt: true);
        Event("Welcome", "Next", "NewDialog", next);

        if (settings.LicenseFile is { } license)
        {
            string rtf = File.ReadAllText(ProjectPaths.ResolveSource(projectFolder, license), Encoding.Latin1);
            if (!rtf.TrimStart().StartsWith(@"{\rtf", StringComparison.Ordinal))
                throw new IOException("The license file must contain RTF markup.");
            Step("License", language["license"], settings.LicenseText ?? language["licenseBody"],
                [("Accept", language["accept"]), ("Back", language["back"]), ("Next", language["next"]), ("Cancel", language["cancel"])],
                "Next", "Cancel");
            Control("License", "Agreement", "ScrollableText", 18, 83, 334, 99, 3, null, rtf);
            Control("License", "Accept", "CheckBox", 18, 187, 230, 15, 3, "SF_ACCEPTED", language["accept"], "Back");
            Event("License", "Back", "NewDialog", "Welcome");
            Event("License", "Next", "NewDialog", "Folder", "SF_ACCEPTED");
            conditions.Add(["License", "Next", "Enable", "SF_ACCEPTED"]);
            conditions.Add(["License", "Next", "Disable", "NOT SF_ACCEPTED"]);
            database.Create("CheckBox", "Property CHAR(72) NOT NULL, Value CHAR(64) LOCALIZABLE PRIMARY KEY Property",
                [["SF_ACCEPTED", "1"]]);
        }

        Step("Folder", language["folder"], settings.FolderText ?? language["folderBody"],
            [("Path", ""), ("Back", language["back"]), ("Next", language["next"]), ("Cancel", language["cancel"])], "Next", "Cancel");
        Control("Folder", "Path", "PathEdit", 18, 99, 334, 21, 3, "INSTALLDIR", null, "Back");
        Event("Folder", "Back", "NewDialog", next == "License" ? "License" : "Welcome");
        Event("Folder", "Next", "SetTargetPath", "INSTALLDIR", sequence: 1);
        Event("Folder", "Next", "NewDialog", "Ready", sequence: 2);

        Step("Ready", language["ready"], settings.ReadyText ?? language["readyBody"],
            [("Back", language["back"]), ("Install", language["install"]), ("Cancel", language["cancel"])], "Install", "Cancel");
        Event("Ready", "Back", "NewDialog", "Folder");
        Event("Ready", "Install", "[SF_WIZARDRUN]", "1", sequence: 1);
        Event("Ready", "Install", "EndDialog", "Return", sequence: 2);

        Step("Progress", language["progress"], settings.ProgressText ?? language["progressBody"],
            [], null, null, modal: false);
        Control("Progress", "Meter", "ProgressBar", 18, 107, 334, 13, 3);
        Step("Finish", language["finish"], settings.FinishText ?? language["finishBody"],
            [("Close", language["close"])], "Close", "Close", sideArt: true);
        Event("Finish", "Close", "EndDialog", "Return");

        if (maintenanceModule is not null)
            images.Add([WizardContract.MaintenanceBinary, new MsiDatabase.StreamFile(maintenanceModule)]);
        if (images.Count != 0)
            database.Create("Binary", "Name CHAR(72) NOT NULL, Data OBJECT NOT NULL PRIMARY KEY Name", images);
        database.Create("Dialog",
            "Dialog CHAR(72) NOT NULL, HCentering SHORT NOT NULL, VCentering SHORT NOT NULL, Width SHORT NOT NULL, Height SHORT NOT NULL, Attributes LONG, Title CHAR(128) LOCALIZABLE, Control_First CHAR(50) NOT NULL, Control_Default CHAR(50), Control_Cancel CHAR(50) PRIMARY KEY Dialog", dialogs);
        database.Create("Control",
            "Dialog_ CHAR(72) NOT NULL, Control CHAR(50) NOT NULL, Type CHAR(20) NOT NULL, X SHORT NOT NULL, Y SHORT NOT NULL, Width SHORT NOT NULL, Height SHORT NOT NULL, Attributes LONG, Property CHAR(50), Text LONGCHAR LOCALIZABLE, Control_Next CHAR(50), Help CHAR(50) LOCALIZABLE PRIMARY KEY Dialog_, Control", controls);
        database.Create("ControlEvent",
            "Dialog_ CHAR(72) NOT NULL, Control_ CHAR(50) NOT NULL, Event CHAR(50) NOT NULL, Argument CHAR(255) NOT NULL LOCALIZABLE, Condition CHAR(255), Ordering SHORT PRIMARY KEY Dialog_, Control_, Event, Argument, Condition", events);
        database.Create("ControlCondition",
            "Dialog_ CHAR(72) NOT NULL, Control_ CHAR(50) NOT NULL, Action CHAR(10) NOT NULL, Condition CHAR(255) NOT NULL PRIMARY KEY Dialog_, Control_, Action, Condition", conditions);
        database.Create("EventMapping",
            "Dialog_ CHAR(72) NOT NULL, Control_ CHAR(50) NOT NULL, Event CHAR(50) NOT NULL, Attribute CHAR(50) NOT NULL PRIMARY KEY Dialog_, Control_, Event",
            [["Progress", "Meter", "SetProgress", "Progress"]]);
        database.Create("TextStyle", "TextStyle CHAR(72) NOT NULL, FaceName CHAR(32) NOT NULL LOCALIZABLE, Size SHORT NOT NULL, Color LONG, StyleBits SHORT PRIMARY KEY TextStyle",
            [["Body", "Segoe UI", 9, null, 0], ["Heading", "Segoe UI", 15, null, 1]]);
        List<object?[]> sequence =
            [["FindRelatedProducts", null, 25], ["LaunchConditions", null, 100],
             ["CostInitialize", null, 800], ["FileCost", null, 900], ["CostFinalize", null, 1000],
             ["Welcome", "NOT Installed AND UILevel = 5 AND NOT REMOVE", 1100],
             ["Progress", "SF_WIZARDRUN", 1250], ["ExecuteAction", null, 1300], ["Finish", "SF_WIZARDRUN", -1]];
        if (maintenanceModule is not null)
            sequence.Add([WizardContract.RestoreFolderAction, WizardContract.RestoreFolderCondition, WizardContract.RestoreFolderSequence]);
        database.Create("InstallUISequence", "Action CHAR(72) NOT NULL, Condition CHAR(255), Sequence SHORT PRIMARY KEY Action", sequence);
    }

    private void Step(string id, string title, string body, (string Id, string Label)[] tabOrder, string? defaultButton,
        string? cancel, bool sideArt = false, bool modal = true)
    {
        dialogs.Add([id, 50, 50, 370, 253, modal ? 3 : 1, language["windowTitle"], tabOrder.FirstOrDefault().Id ?? "Heading", defaultButton, cancel]);
        bool showSide = sideArt && settings.DialogImage is not null;
        bool showBanner = !showSide && settings.BannerImage is not null;
        int left = showSide ? 119 : 18;
        if (showSide)
            Control(id, "Artwork", "Bitmap", 0, 0, 105, 212, 1, null, "DialogImage");
        else if (showBanner)
            Control(id, "Artwork", "Bitmap", 0, 0, 370, 37, 1, null, "BannerImage");
        Control(id, "Heading", "Text", left, showBanner ? 40 : 18, 352 - left, 22, 3, null, "{\\Heading}" + title);
        Control(id, "Body", "Text", left, showBanner ? 63 : 48, 352 - left, 20, 3, null, body);
        var buttons = tabOrder.Where(item => item.Id is not ("Path" or "Accept")).ToArray();
        for (int i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            int tab = Array.IndexOf(tabOrder, button);
            string next = tabOrder[(tab + 1) % tabOrder.Length].Id;
            Control(id, button.Id, "PushButton", 352 - 63 * (buttons.Length - i), 224, 57, 17, 3, null, button.Label, next);
        }
        if (cancel == "Cancel")
            Event(id, cancel, "EndDialog", "Exit");
    }

    private void Event(string dialog, string control, string action, string argument, string condition = "1", int sequence = 1) =>
        events.Add([dialog, control, action, argument, condition, sequence]);

    private void Control(string dialog, string id, string type, int x, int y, int width, int height, int flags,
        string? property = null, string? text = null, string? next = null) =>
        controls.Add([dialog, id, type, x, y, width, height, flags, property, text, next, null]);

    private void AddImage(string id, string source) =>
        images.Add([id, new MsiDatabase.StreamFile(ProjectPaths.ResolveSource(projectFolder, source))]);
}
