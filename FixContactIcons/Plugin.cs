using System.Text.Json;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.NET.Common;
using BepInExResoniteShim;
using BepisResoniteWrapper;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;
using SkyFrost.Base;
using User = SkyFrost.Base.User;

namespace FixContactIcons;

[ResonitePlugin(PluginMetadata.GUID, PluginMetadata.NAME, PluginMetadata.VERSION, PluginMetadata.AUTHORS, PluginMetadata.REPOSITORY_URL)]
[BepInDependency(BepInExResoniteShim.PluginMetadata.GUID, BepInDependency.DependencyFlags.HardDependency)]
public class Plugin : BasePlugin
{
    internal static new ManualLogSource Log = null!;

    internal static ConfigEntry<bool> UpdateContactAfterEnsure = null!;

    private static readonly HttpClient HttpClient = new HttpClient();
    private static readonly Dictionary<string, Contact?> ContactCache = new Dictionary<string, Contact?>();

    public override void Load()
    {
        Log = base.Log;

        UpdateContactAfterEnsure = Config.Bind("General", "Update contact after ensure", true, "Update the Contact after ensuring that they have a Profile");

        HarmonyInstance.PatchAll();

        ResoniteHooks.OnEngineReady += () =>
        {
            // We could probably find a Method to patch for refreshing all Contacts, but this is fine for now
            Engine.Current.Cloud.Contacts.ForeachContactData(EnsureProfile);

            Engine.Current.Cloud.Contacts.ContactRemoved += EnsureProfile;
            Engine.Current.Cloud.Contacts.ContactAdded += EnsureProfile;
            Engine.Current.Cloud.Contacts.ContactUpdated += EnsureProfile;
        };

        Log.LogInfo($"Plugin {PluginMetadata.GUID} is loaded!");
    }

    [HarmonyPatch(typeof(NotificationPanel), "AddNotification")]
    [HarmonyPatch(new Type[] { typeof(string), typeof(string), typeof(Uri), typeof(colorX), typeof(NotificationType), typeof(string), typeof(Uri), typeof(IAssetProvider<AudioClip>) })]
    public class AddNotificationPatch
    {
        [HarmonyPrefix]
        private static void Prefix(string userId, ref Uri overrideProfile)
        {
            if (overrideProfile != null) return;

            if (string.IsNullOrEmpty(userId)) return;

            if (!ContactCache.TryGetValue(userId, out Contact? contact) || string.IsNullOrEmpty(contact?.Profile?.IconUrl)) return;
            if (!Uri.TryCreate(contact.Profile.IconUrl, UriKind.Absolute, out Uri? profileUrl)) return;

            overrideProfile = profileUrl;
        }
    }

    private static async void EnsureProfile(ContactData cd)
    {
        try
        {
            bool ensured = await EnsureProfile(cd.Contact);
            if (!ensured || !UpdateContactAfterEnsure.Value) return;

            RadiantDashScreen? contactScreen = Userspace.UserspaceWorld?.GetRadiantDash()?.Dash?.Screens?.FirstOrDefault(x => x is LegacyRadiantScreenWrapper<ContactsDialog> || x.Label.Value.Contains("Contacts") || x.Slot.GetComponent<LocaleStringDriver>()?.Key?.Value == "Dash.Screens.Contacts");
            ContactItem? theContact = contactScreen?.Slot?.GetComponentInChildren<ContactItem>(x => x.Contact.ContactUserId == cd.Contact.ContactUserId);

            theContact?.World?.RunSynchronously(() => theContact.Update(cd.Contact, cd));
        }
        catch (InvalidOperationException e) when (e.Message.Contains("Collection was modified"))
        {
            // Ignore this specific Exception
        }
        catch (Exception e)
        {
            Log.LogError(e);
        }
    }

    private static async Task<bool> EnsureProfile(Contact contact)
    {
        ContactCache[contact.ContactUserId] = contact;

        if (contact.Profile != null) return false;

        User? user = await GetUser(contact.ContactUserId);
        if (user?.Profile == null) return false;

        contact.Profile = user.Profile;

        Log.LogDebug($"Ensured Profile for {contact.ContactUserId}");

        return true;
    }

    private static async Task<User?> GetUser(string userId)
    {
        HttpResponseMessage response = await HttpClient.GetAsync($"{Engine.Current.Cloud.ApiEndpoint}/users/{userId}").ConfigureAwait(false);

        return response.IsSuccessStatusCode
                ? JsonSerializer.Deserialize<User>(await response.Content.ReadAsStringAsync())
                : null;
    }
}