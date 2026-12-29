using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Core;
using SwarmUI.Utils;
using SwarmUI.WebAPI;

namespace Hartsy.Extensions.ComicBookGenerator.WebAPI;

[API.APIClass("API routes related to ComicBookGenerator extension")]
public static class ComicBookGeneratorAPI
{
    public static class ComicBookPermissions
    {
        public static readonly PermInfoGroup ComicBookPermGroup = new("ComicBookGen", "Permissions for Comic Book Generator.");
        public static readonly PermInfo PermComicProject = Permissions.Register(new("comicbook_project", "Comic Project Access", "Allows saving and loading comic projects.", PermissionDefault.USER, ComicBookPermGroup));
        public static readonly PermInfo PermLayout = Permissions.Register(new("comicbook_layout", "Comic Layout Access", "Allows updating comic layout state.", PermissionDefault.USER, ComicBookPermGroup));
    }

    /// <summary>Register the routes used by the editor, including background autosaves.</summary>
    public static void Register()
    {
        API.RegisterAPICall(GetLastProject, false, ComicBookPermissions.PermComicProject);
        API.RegisterAPICall(SaveComicProject, false, ComicBookPermissions.PermComicProject);
        API.RegisterAPICall(UpdateLayout, false, ComicBookPermissions.PermLayout);
    }

    /// <summary>Only a first visit gets a blank project. Never replace unreadable data with a new project.</summary>
    private static JObject Load(User user)
    {
        string saved = user.GetGenericData("comicbookgenerator", "project");
        if (saved is not null)
        {
            try
            {
                JObject project = JObject.Parse(saved);
                return ValidProject(project) ? project : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
        return new JObject
        {
            ["projectInfo"] = new JObject
            {
                ["title"] = "Untitled Comic",
                ["author"] = "",
                ["description"] = "",
                ["version"] = "1.0",
                ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["lastModified"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["id"] = $"project_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"
            },
            ["data"] = new JObject(),
            ["characters"] = new JArray(),
            ["story"] = new JObject(),
            ["layout"] = new JObject(),
            ["assets"] = new JObject(),
            ["publication"] = new JObject()
        };
    }

    /// <summary>Validate the sections the editor expects before replacing a saved project.</summary>
    private static bool ValidProject(JObject project)
    {
        HashSet<string> ids = new();
        return project["projectInfo"] is JObject info && info["id"]?.Type == JTokenType.String
            && !string.IsNullOrWhiteSpace((string)info["id"])
            && project["characters"] is JArray characters && characters.All(c => c is JObject && c["id"]?.Type == JTokenType.String
                && !string.IsNullOrWhiteSpace((string)c["id"]) && ids.Add((string)c["id"]))
            && project["story"] is JObject story && story["setting"] is null or JObject
            && story["themes"] is null or JArray && story["subGenres"] is null or JArray
            && ValidMap(story["characterArcs"]) && ValidMap(story["characterScreenTime"])
            && project["publication"] is JObject publication && ValidMap(publication["qualityChecks"])
            && project["layout"] is JObject layout && (!layout.HasValues || ValidLayout(layout));
    }

    /// <summary>JavaScript Map requires pairs and silently drops duplicate keys when loading.</summary>
    private static bool ValidMap(JToken data)
    {
        HashSet<string> keys = new();
        return data is null || data is JArray entries && entries.All(entry => entry is JArray { Count: 2 }
            && entry[0].Type == JTokenType.String && keys.Add((string)entry[0]));
    }

    /// <summary>Require a selectable page index for the supplied pages.</summary>
    private static bool ValidLayout(JObject layout)
    {
        return layout["pages"] is JArray pages && pages.All(p => p is JObject && p["panels"] is JArray)
            && layout["currentPage"]?.Type == JTokenType.Integer && int.TryParse(layout["currentPage"].ToString(), out int index)
            && index >= 0 && index < Math.Max(1, pages.Count);
    }

    /// <summary>Return the current user's last saved project.</summary>
    [API.APIDescription("Loads the user's comic project, or a blank editor on first use.", "{ success: true, data: object }")]
    public static Task<JObject> GetLastProject(Session session)
    {
        JObject project = Load(session.User);
        return Task.FromResult(project is null ? UnreadableProject() : new JObject { ["success"] = true, ["data"] = project });
    }

    /// <summary>Report a damaged record without enabling autosave.</summary>
    private static JObject UnreadableProject()
    {
        return Utilities.ErrorObj("The saved comic project could not be read. Its contents were left unchanged.", "comic_load_failed");
    }

    /// <summary>Save the named projectData field, never the request envelope.</summary>
    [API.APIDescription("Saves the user's comic project. Changing the layout requires comicbook_layout.", "{ success: true, auto: bool, revision: string }")]
    public static Task<JObject> SaveComicProject(Session session,
        [API.APIParameter("Request containing projectData from GetLastProject, including the latest projectInfo.revision.")] JObject raw,
        [API.APIParameter("Whether this is an automatic save.")] bool isAutoSave = false)
    {
        if (raw["projectData"] is not JObject project || !ValidProject(project))
        {
            return Task.FromResult(Utilities.ErrorObj("Invalid comic project.", "invalid_project"));
        }
        return Task.FromResult(Save(session.User, project, null, project["projectInfo"]["revision"], isAutoSave));
    }

    /// <summary>Update only the layout on the user's existing project.</summary>
    [API.APIDescription("Updates pages and the current page. Requires comicbook_project as well as comicbook_layout.", "{ success: true, revision: string }")]
    public static Task<JObject> UpdateLayout(Session session,
        [API.APIParameter("Request containing pages, currentPage and the latest project revision.")] JObject raw)
    {
        if (!session.User.HasPermission(ComicBookPermissions.PermComicProject))
        {
            return Task.FromResult(Utilities.ErrorObj("Comic project access is required.", "bad_permissions"));
        }
        if (!ValidLayout(raw))
        {
            return Task.FromResult(Utilities.ErrorObj("Invalid comic layout.", "invalid_layout"));
        }
        JObject layout = new() { ["pages"] = raw["pages"], ["currentPage"] = raw["currentPage"] };
        return Task.FromResult(Save(session.User, null, layout, raw["revision"], true));
    }

    /// <summary>Check for another editor's changes and verify SwarmUI persisted the new version before acknowledging it.</summary>
    private static JObject Save(User user, JObject project, JObject layout, JToken revision, bool auto)
    {
        if (Program.NoPersist || !user.MayCreateSessions)
        {
            return Utilities.ErrorObj("Project storage is disabled for this account or server.", "storage_disabled");
        }
        lock (user.UserLock)
        {
            JObject previous = Load(user);
            if (previous is null)
            {
                return UnreadableProject();
            }
            if (!JToken.DeepEquals(revision, previous["projectInfo"]["revision"]))
            {
                return Utilities.ErrorObj("The comic was saved in another tab. Copy your edits before reloading.", "comic_conflict");
            }
            if (layout is not null)
            {
                project = previous;
                project["layout"]["pages"] = layout["pages"];
                project["layout"]["currentPage"] = layout["currentPage"];
            }
            else if (!user.HasPermission(ComicBookPermissions.PermLayout) && !JToken.DeepEquals(previous["layout"], project["layout"]))
            {
                return Utilities.ErrorObj("Comic layout access is required to change the layout.", "bad_permissions");
            }
            string next = Guid.NewGuid().ToString("N");
            project["projectInfo"]["revision"] = next;
            project["projectInfo"]["lastModified"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string text = project.ToString(Formatting.None);
            user.SaveGenericData("comicbookgenerator", "project", text);
            if (user.GetGenericData("comicbookgenerator", "project") != text)
            {
                return Utilities.ErrorObj("SwarmUI could not save the comic project to this account.", "storage_failed");
            }
            return new JObject { ["success"] = true, ["auto"] = auto, ["revision"] = next };
        }
    }
}
