// Fiddler Classic / JScript.NET. Setup: docs/FIDDLER.md.
import System;
import Fiddler;

class Handlers
{
    public static RulesOption("Redirect HTTP to MintServer", "MintServer")
    var MintServerEnabled: boolean = true;

    public static RulesOption("Redirect native local account login", "MintServer")
    var MintServerNativeLogin: boolean = false;

    public static RulesOption("Redirect phone password auto-registration", "MintServer")
    var MintServerPhoneLogin: boolean = false;

    // Only these recovered Global SDK paths are matched for the game/launcher processes.
    // Add an exact host only after observing it if Fiddler cannot identify the process.
    static var MintServerPhoneHosts: String[] = [];
    static var MintServerPhonePaths: String[] = [
        "/c/api/config/getV2", "/c/api/phone/password/exist", "/c/api/phone/login/password"
    ];

    // Match PatcherAddress in the configuration used by the running server.
    static var MintServerBaseUrl: String = "http://127.0.0.1:10001";

    // This host occurs in the bundled notice assets; current client use is unverified.
    // Add only the exact hosts observed for the client's patcher requests.
    static var MintServerHosts: String[] = ["serverlist-yh.wmupd.com"];

    // Client Patch_Windows.json and the launcher's retained public server-list URLs.
    // On these CDN hosts, only server-list paths are redirected; updates stay upstream.
    static var MintServerListHosts: String[] = ["yhcdn1.wmupd.com", "yhcdn2.wmupd.com"];

    // Recovered Passport and main SDK fallback domains; configured domains take precedence in the client.
    static var MintServerNativeAuthHosts: String[] = [
        "passport.wanmei.com", "user.laohu.com", "user.wanmei.com", "sapi.laohu.com"
    ];
    static var MintServerNativeAuthPaths: String[] = [
        "/sso/api/getLoginData", "/sso/api/login", "/openApi/third/pwNativeLogin"
    ];
    // Unsupported account actions fail on the local server; public SDK initialization stays upstream.
    static var MintServerNativeAuthPrefixes: String[] = [
        "/sso/api/", "/openApi/third/", "/openApi/sms/", "/openApi/secureAuth/", "/sdkapi/v2/user/"
    ];

    // Add the actual server-list path here if the client uses a different filename.
    static var MintServerServerListPaths: String[] = [
        "/serverlist_hhtest.json",
        "/clientRes/CCB1-ServerList/serverlist_hhtest.json",
        "/clientRes/OBServerList/YHob.json"
    ];

    static function Contains(values: String[], value: String, comparison: StringComparison): boolean
    {
        for (var i: int = 0; i < values.Length; i++)
        {
            if (System.String.Equals(values[i], value, comparison))
            {
                return true;
            }
        }
        return false;
    }

    static function IsNativeAuthPath(path: String): boolean
    {
        if (Contains(MintServerNativeAuthPaths, path, StringComparison.Ordinal))
        {
            return true;
        }
        for (var i: int = 0; i < MintServerNativeAuthPrefixes.Length; i++)
        {
            if (path.indexOf(MintServerNativeAuthPrefixes[i]) == 0)
            {
                return true;
            }
        }
        return false;
    }

    static function IsGameSdkProcess(oSession: Session): boolean
    {
        var processInfo: String = oSession["x-processinfo"];
        if (processInfo == null || processInfo.Length == 0) return false;
        var name: String = processInfo.split(":")[0];
        return System.String.Equals(name, "htgame", StringComparison.OrdinalIgnoreCase)
            || System.String.Equals(name, "ntegame", StringComparison.OrdinalIgnoreCase);
    }

    static function OnBeforeRequest(oSession: Session)
    {
        // HTTPS CONNECT must remain a tunnel to the original host. Fiddler decrypts
        // it before the inner HTTP request can be rewritten onto the local service.
        if (!MintServerEnabled || oSession.HTTPMethodIs("CONNECT"))
        {
            return;
        }

        var original: Uri = new Uri(oSession.fullUrl);
        if (original.Scheme != "http" && original.Scheme != "https")
        {
            return;
        }

        var path: String = original.AbsolutePath;
        var isList: boolean = Contains(MintServerServerListPaths, path, StringComparison.Ordinal);
        var nativeAuth: boolean = MintServerNativeLogin
            && Contains(MintServerNativeAuthHosts, original.Host, StringComparison.OrdinalIgnoreCase)
            && IsNativeAuthPath(path);
        var phoneAuth: boolean = MintServerPhoneLogin && Contains(MintServerPhonePaths, path, StringComparison.Ordinal)
            && (IsGameSdkProcess(oSession) || Contains(MintServerPhoneHosts, original.Host, StringComparison.OrdinalIgnoreCase));
        var matchesHost: boolean = Contains(MintServerHosts, original.Host, StringComparison.OrdinalIgnoreCase)
            || (isList && Contains(MintServerListHosts, original.Host, StringComparison.OrdinalIgnoreCase));
        if (!matchesHost && !nativeAuth && !phoneAuth)
        {
            return;
        }

        if (isList)
        {
            path = "/serverlist_hhtest.json";
        }

        // Changing fullUrl also changes the upstream scheme and HTTP Host header.
        // Methods and bodies are preserved; missing local routes retain their 404/405.
        oSession.fullUrl = MintServerBaseUrl + path + original.Query;
        oSession["x-overrideGateway"] = "DIRECT";
        oSession["x-mintserver-rewritten"] = "true";
        oSession["ui-color"] = "green";
        oSession["ui-comments"] = phoneAuth ? "MintServer phone password" : (nativeAuth ? "MintServer native account" : "MintServer HTTP");

        // Avoid serving a cached official server list after enabling redirection.
        oSession.oRequest.headers.Remove("If-None-Match");
        oSession.oRequest.headers.Remove("If-Modified-Since");
        oSession.oRequest.headers["Cache-Control"] = "no-cache";
    }

    static function OnBeforeResponse(oSession: Session)
    {
        if (oSession["x-mintserver-rewritten"] == "true")
        {
            oSession.oResponse.headers["Cache-Control"] = "no-store";
        }
    }
}
