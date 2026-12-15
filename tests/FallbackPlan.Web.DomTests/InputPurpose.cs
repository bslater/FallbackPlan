using Microsoft.Playwright;

namespace FallbackPlan.Web.DomTests;

/// <summary>
/// Whether a field says what it asks for, in words a browser and a password
/// manager read, and takes what they and a person paste into it: WCAG 2.2's
/// identify input purpose (1.3.5) and accessible authentication (3.3.8).
/// </summary>
/// <remarks>
/// A password or passphrase is asked for either as one the person already
/// holds or as one they are choosing, and its field says which by its
/// <c>autocomplete</c> token, so a password manager can fill the one and
/// offer to keep the other, and nobody has to recall and type a long secret
/// to get in. Any other token a field gives has to be one the HTML standard
/// names, or nothing reads it. And a field that cancels a paste makes a
/// person type what they could have pasted. Only what is shown is judged,
/// so each screen that asks has to be visited; what each field there should
/// say is the screen's own to state.
/// </remarks>
internal static class InputPurpose
{
    /// <summary>
    /// Each shown password field that says neither current-password nor
    /// new-password, each shown field whose autocomplete no browser reads,
    /// and each shown field that cancels a paste.
    /// </summary>
    public static async Task<IReadOnlyList<string>> UnsaidAsync(IPage page) =>
        await page.EvaluateAsync<string[]>(
            """
            () => {
              const names = new Set(["name", "honorific-prefix", "given-name", "additional-name", "family-name",
                "honorific-suffix", "nickname", "username", "new-password", "current-password", "one-time-code",
                "organization-title", "organization", "street-address", "address-line1", "address-line2",
                "address-line3", "address-level4", "address-level3", "address-level2", "address-level1",
                "country", "country-name", "postal-code", "cc-name", "cc-given-name", "cc-additional-name",
                "cc-family-name", "cc-number", "cc-exp", "cc-exp-month", "cc-exp-year", "cc-csc", "cc-type",
                "transaction-currency", "transaction-amount", "language", "bday", "bday-day", "bday-month",
                "bday-year", "sex", "url", "photo", "tel", "tel-country-code", "tel-national", "tel-area-code",
                "tel-local", "tel-extension", "email", "impp"]);
              const contact = new Set(["tel", "tel-country-code", "tel-national", "tel-area-code", "tel-local",
                "tel-extension", "email", "impp"]);
              const read = value => {
                const tokens = value.trim().toLowerCase().split(/\s+/).filter(Boolean);
                if (tokens.length === 1 && (tokens[0] === "on" || tokens[0] === "off")) {
                  return tokens[0];
                }
                if (tokens.at(-1) === "webauthn") {
                  tokens.pop();
                }
                const name = tokens.pop();
                if (!names.has(name)) {
                  return null;
                }
                if (["home", "work", "mobile", "fax", "pager"].includes(tokens.at(-1))) {
                  if (!contact.has(name)) {
                    return null;
                  }
                  tokens.pop();
                }
                if (["shipping", "billing"].includes(tokens.at(-1))) {
                  tokens.pop();
                }
                if (tokens.length === 1 && tokens[0].startsWith("section-")) {
                  tokens.pop();
                }
                return tokens.length === 0 ? name : null;
              };
              const place = field => `<${field.tagName.toLowerCase()}${field.tagName === "INPUT" ? ` type="${field.type}"` : ""} id="${field.id}">`;
              const found = [];
              for (const field of document.querySelectorAll("input, textarea")) {
                if (field.getClientRects().length === 0) {
                  continue;
                }
                const given = field.getAttribute("autocomplete");
                const said = given === null ? null : read(given);
                if (given !== null && given.trim() !== "" && said === null) {
                  found.push(`said "${given}", which no browser reads | ${place(field)}`);
                }
                if (field.type === "password" && said !== "current-password" && said !== "new-password") {
                  found.push(`a password that says ${given === null || given.trim() === "" ? "nothing" : `"${given}"`} | ${place(field)}`);
                }
                const paste = new ClipboardEvent("paste", { bubbles: true, cancelable: true, clipboardData: new DataTransfer() });
                if (!field.dispatchEvent(paste)) {
                  found.push(`refuses a paste | ${place(field)}`);
                }
              }
              return found;
            }
            """);
}
