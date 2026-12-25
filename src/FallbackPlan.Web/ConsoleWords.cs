using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace FallbackPlan.Web;

/// <summary>
/// The words the console's page says, given to the browser in the language it
/// asks for (ADR-0237 §2).
/// </summary>
/// <remarks>
/// The page imports them as a module before its own script runs, so no word
/// is drawn before the words are there. The module is the language chosen and
/// every word of <c>Resources/Page.resx</c>, each in that language or, where
/// the language has no word for it, in English.
/// </remarks>
internal static class ConsoleWords
{
    private static readonly ResourceManager Manager =
        new("FallbackPlan.Web.Resources.Page", typeof(ConsoleWords).Assembly);

    // The neutral words are English: a browser that names English, or no
    // language the build has words for, is given them under this name.
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    /// <summary>Answers a request for the words.</summary>
    /// <param name="context">The request, whose Accept-Language chooses the words' language.</param>
    /// <returns>A task completing once the words are written.</returns>
    public static async Task ServeAsync(HttpContext context)
    {
        var culture = ChooseFor(context.Request);
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/javascript; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.Vary = HeaderNames.AcceptLanguage;
        await context.Response.Body.WriteAsync(Module(culture), context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// The language a browser's request is answered in: the first of the
    /// browser's preference the build has words for, a regional tag taking its
    /// language's; English when there is none.
    /// </summary>
    /// <param name="request">The request, whose Accept-Language is the browser's preference.</param>
    /// <returns>The culture chosen.</returns>
    public static CultureInfo ChooseFor(HttpRequest request) => Choose(request.GetTypedHeaders().AcceptLanguage);

    private static CultureInfo Choose(IList<StringWithQualityHeaderValue> acceptLanguage)
    {
        // A stable sort: languages of one weight keep the order written.
        foreach (var range in acceptLanguage.Where(range => (range.Quality ?? 1) > 0).OrderByDescending(range => range.Quality ?? 1))
        {
            var tag = range.Value.Value;
            if (tag is null or "*")
            {
                continue;
            }

            CultureInfo asked;
            try
            {
                asked = CultureInfo.GetCultureInfo(tag);
            }
            catch (CultureNotFoundException)
            {
                continue;
            }

            for (var culture = asked; !culture.Equals(CultureInfo.InvariantCulture); culture = culture.Parent)
            {
                if (culture.Equals(English))
                {
                    return English;
                }

                // The manager keeps the set it fell back to under each culture
                // it fell back through, so a culture once said in English
                // answers with the neutral set: its words are its own only
                // where its set is another.
                var own = Manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
                if (own is not null && !ReferenceEquals(own, Neutral()))
                {
                    return culture;
                }
            }
        }

        return English;
    }

    private static ResourceSet Neutral() =>
        Manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: true)
            ?? throw new InvalidOperationException(Resources.Strings.FormatWebConsoleHost_EmbeddedAssetMissing("Page.resources"));

    private static byte[] Module(CultureInfo culture)
    {
        var words = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Neutral())
        {
            var key = (string)entry.Key;
            words[key] = Manager.GetString(key, culture) ?? (string)entry.Value!;
        }

        var module = new StringBuilder()
            .Append("export const lang = ").Append(JsonSerializer.Serialize(culture.Name)).Append(";\n")
            .Append("export const words = ").Append(JsonSerializer.Serialize(words)).Append(";\n");
        return Encoding.UTF8.GetBytes(module.ToString());
    }
}
