using System.Text.Json;
using BepInEx;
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

    private static readonly HttpClient HttpClient = new HttpClient();
    private static readonly Dictionary<string, Contact?> ContactCache = new Dictionary<string, Contact?>();

    public override void Load()
    {
        Log = base.Log;

        HarmonyInstance.PatchAll();

        ResoniteHooks.OnEngineReady += () =>
        {
            // We could probably find a Method to patch for refreshing all Contacts, but this is fine for now
            Engine.Current.Cloud.Contacts.ForeachContact(async void (c) =>
            {
                try
                {
                    await EnsureProfile(c);
                }
                catch (Exception e)
                {
                    Log.LogError(e);
                }
            });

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
            if (string.IsNullOrEmpty(userId) || overrideProfile != null) return;
            if (!ContactCache.TryGetValue(userId, out Contact? contact) || string.IsNullOrEmpty(contact?.Profile?.IconUrl)) return;

            overrideProfile = new Uri(contact.Profile.IconUrl);
        }
    }

    private static async void EnsureProfile(ContactData cd)
    {
        try
        {
            User? newUser = await EnsureProfile(cd.Contact);
            if (newUser == null) return;

            List<ContactItem> contacts = new List<ContactItem>();
            Userspace.UserspaceWorld?.GetRadiantDash()?.Dash?.Screens?.FirstOrDefault(x => x is LegacyRadiantScreenWrapper<ContactsDialog>
                                                                                           || x.Label.Value.Contains("Contacts")
                                                                                           || x.Slot.GetComponent<LocaleStringDriver>()?.Key?.Value == "Dash.Screens.Contacts")?.Slot?.GetComponentsInChildren(contacts, x => x.Contact == cd.Contact || x.Data == cd);

            if (contacts.Count <= 0) return;

            foreach (ContactItem contact in contacts)
            {
                contact.Update(newUser);
            }
        }
        catch (Exception e)
        {
            Log.LogError(e);
        }
    }

    private static async Task<User?> EnsureProfile(Contact contact)
    {
        try
        {
            ContactCache[contact.ContactUserId] = contact;

            if (contact.Profile != null) return null;

            User? user = await GetUser(contact.ContactUserId);
            if (user?.Profile == null) return null;

            contact.Profile = user.Profile;

            return user;
        }
        catch (Exception e)
        {
            Log.LogError(e);
            return null;
        }
    }

    private static async Task<User?> GetUser(string userId)
    {
        HttpResponseMessage response = await HttpClient.GetAsync($"{Engine.Current.Cloud.ApiEndpoint}/users/{userId}").ConfigureAwait(false);

        return response.IsSuccessStatusCode
                ? JsonSerializer.Deserialize<User>(await response.Content.ReadAsStringAsync())
                : null;
    }
}