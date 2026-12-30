namespace Bastion.Server.Microsoft365;

/// <summary>Namen der Lizenzen. Microsoft nennt in der Schnittstelle nur Kürzel. Was hier fehlt, steht als Kürzel da.</summary>
public static class M365Skus
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["O365_BUSINESS_ESSENTIALS"] = "Microsoft 365 Business Basic", ["SMB_BUSINESS_ESSENTIALS"] = "Microsoft 365 Business Basic", ["O365_BUSINESS_PREMIUM"] = "Microsoft 365 Business Standard", ["SMB_BUSINESS_PREMIUM"] = "Microsoft 365 Business Standard",
        ["SPB"] = "Microsoft 365 Business Premium", ["O365_BUSINESS"] = "Microsoft 365 Apps for Business", ["SMB_BUSINESS"] = "Microsoft 365 Apps for Business", ["OFFICESUBSCRIPTION"] = "Microsoft 365 Apps for Enterprise",
        ["SPE_E3"] = "Microsoft 365 E3", ["SPE_E5"] = "Microsoft 365 E5", ["SPE_F1"] = "Microsoft 365 F3", ["M365_F1"] = "Microsoft 365 F1", ["M365_F1_COMM"] = "Microsoft 365 F1", ["Microsoft_365_E3_(no_Teams)"] = "Microsoft 365 E3 (ohne Teams)", ["Microsoft_365_E5_(no_Teams)"] = "Microsoft 365 E5 (ohne Teams)",
        ["STANDARDPACK"] = "Office 365 E1", ["STANDARDWOFFPACK"] = "Office 365 E2", ["ENTERPRISEPACK"] = "Office 365 E3", ["ENTERPRISEPREMIUM"] = "Office 365 E5", ["DESKLESSPACK"] = "Office 365 F3",
        ["EXCHANGESTANDARD"] = "Exchange Online (Plan 1)", ["EXCHANGEENTERPRISE"] = "Exchange Online (Plan 2)", ["EXCHANGEDESKLESS"] = "Exchange Online Kiosk", ["EXCHANGEARCHIVE_ADDON"] = "Exchange Online Archiving", ["EXCHANGEARCHIVE"] = "Exchange Online Archiving",
        ["AAD_PREMIUM"] = "Entra ID P1", ["AAD_PREMIUM_P2"] = "Entra ID P2", ["EMS"] = "Enterprise Mobility + Security E3", ["EMSPREMIUM"] = "Enterprise Mobility + Security E5", ["INTUNE_A"] = "Intune (Plan 1)", ["INTUNE_A_D"] = "Intune (Device)",
        ["ATP_ENTERPRISE"] = "Defender for Office 365 (Plan 1)", ["THREAT_INTELLIGENCE"] = "Defender for Office 365 (Plan 2)", ["MDE_SMB"] = "Defender for Business", ["DEFENDER_ENDPOINT_P1"] = "Defender for Endpoint P1", ["WIN_DEF_ATP"] = "Defender for Endpoint P2", ["ADALLOM_STANDALONE"] = "Defender for Cloud Apps",
        ["SHAREPOINTSTANDARD"] = "SharePoint Online (Plan 1)", ["SHAREPOINTENTERPRISE"] = "SharePoint Online (Plan 2)", ["SHAREPOINTSTORAGE"] = "SharePoint Extra Storage", ["WACONEDRIVESTANDARD"] = "OneDrive for Business (Plan 1)", ["WACONEDRIVEENTERPRISE"] = "OneDrive for Business (Plan 2)",
        ["MCOEV"] = "Teams Phone Standard", ["MCOMEETADV"] = "Teams Audio Conferencing", ["MCOPSTN1"] = "Teams Domestic Calling Plan", ["MCOPSTN2"] = "Teams International Calling Plan", ["PHONESYSTEM_VIRTUALUSER"] = "Teams Phone Ressourcenkonto", ["MEETING_ROOM"] = "Teams-Räume Standard", ["Microsoft_Teams_Rooms_Pro"] = "Teams-Räume Pro", ["Microsoft_Teams_Rooms_Basic"] = "Teams-Räume Basic", ["MCOCAP"] = "Teams Shared Device",
        ["Microsoft_Teams_Enterprise_New"] = "Teams Enterprise", ["Teams_Ess"] = "Teams Essentials", ["TEAMS_EXPLORATORY"] = "Teams Exploratory", ["Microsoft_Teams_Premium"] = "Teams Premium", ["TEAMS_FREE"] = "Teams (Free)",
        ["VISIOCLIENT"] = "Visio (Plan 2)", ["VISIOONLINE_PLAN1"] = "Visio (Plan 1)", ["PROJECTPROFESSIONAL"] = "Project (Plan 3)", ["PROJECTPREMIUM"] = "Project (Plan 5)", ["PROJECT_P1"] = "Project (Plan 1)", ["PROJECT_PLAN1_DEPT"] = "Project (Plan 1)",
        ["POWER_BI_STANDARD"] = "Power BI (Free)", ["POWER_BI_PRO"] = "Power BI Pro", ["PBI_PREMIUM_PER_USER"] = "Power BI Premium per User", ["FLOW_FREE"] = "Power Automate (Free)", ["FLOW_PER_USER"] = "Power Automate per User", ["POWERAPPS_DEV"] = "Power Apps für Entwickler", ["POWERAPPS_VIRAL"] = "Power Apps (Trial)",
        ["Microsoft_365_Copilot"] = "Microsoft 365 Copilot", ["CCIBOTS_PRIVPREV_VIRAL"] = "Copilot Studio (Trial)", ["STREAM"] = "Microsoft Stream", ["FORMS_PRO"] = "Dynamics 365 Customer Voice (Trial)", ["WINDOWS_STORE"] = "Windows Store for Business", ["RIGHTSMANAGEMENT_ADHOC"] = "Rechteverwaltung (Ad-hoc)", ["RIGHTSMANAGEMENT"] = "Azure Information Protection (Plan 1)",
        ["WIN10_PRO_ENT_SUB"] = "Windows Enterprise E3", ["WIN10_VDA_E3"] = "Windows Enterprise E3", ["WIN10_VDA_E5"] = "Windows Enterprise E5", ["CPC_B_2C_8RAM_128GB"] = "Windows 365 Business (2 vCPU, 8 GB, 128 GB)", ["DYN365_BUSINESS_CENTRAL_ESSENTIAL"] = "Dynamics 365 Business Central Essentials", ["CLIPCHAMP"] = "Clipchamp",
    };
    /// <summary>Kosten nichts, liegen in fast jedem Verzeichnis und haben zehntausende Plätze.</summary>
    private static readonly HashSet<string> Gratis = new(StringComparer.OrdinalIgnoreCase)
    {
        "FLOW_FREE", "POWER_BI_STANDARD", "TEAMS_EXPLORATORY", "TEAMS_FREE", "POWERAPPS_DEV", "POWERAPPS_VIRAL", "CCIBOTS_PRIVPREV_VIRAL", "STREAM", "FORMS_PRO", "WINDOWS_STORE", "RIGHTSMANAGEMENT_ADHOC", "PHONESYSTEM_VIRTUALUSER", "Microsoft_Teams_Rooms_Basic", "CLIPCHAMP", "MICROSOFT_BUSINESS_CENTER",
    };

    public static string Name(string part) => Names.GetValueOrDefault(part) ?? part.Replace('_', ' ');
    public static bool Free(string part, int bought) => Gratis.Contains(part) || part.EndsWith("_VIRAL", StringComparison.OrdinalIgnoreCase) || part.EndsWith("_FREE", StringComparison.OrdinalIgnoreCase) || bought >= 10_000;
}
