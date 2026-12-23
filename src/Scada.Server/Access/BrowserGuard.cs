namespace Scada.Server.Access;

public static class BrowserGuard
{
    // 指令與設定的內容都很短，16 KB 已足夠，避免未登入者送入巨大資料占滿磁碟。
    public const long MaxBodyBytes = 16 * 1024;

    // 惡意網頁可能叫使用者的瀏覽器連到本機伺服器。中控畫面不是瀏覽器，不會送出這些標頭，因此可以直接拒絕。
    public static void UseBrowserGuard(this WebApplication app) => app.Use(async (context, next) =>
    {
        var headers = context.Request.Headers;
        bool otherSite = headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site";
        // 使用者自己點連結開啟查詢網址（例如 README 的即時資料連結）仍可使用。
        bool openedByUser = HttpMethods.IsGet(context.Request.Method) && headers["Sec-Fetch-Mode"] == "navigate";
        if (headers.ContainsKey("Origin") || (otherSite && !openedByUser))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next();
    });
}
