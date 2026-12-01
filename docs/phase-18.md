# Stage 18 · Staff messages and attachments

Mustafa authorized Stage 18. The messages workspace is available from each role. Staff can find active accounts, open a direct conversation, reply to an existing message, and send up to four PDF, JPEG or PNG attachments within the configured combined attachment limit. The default is 25 MiB. A conversation shows dates, unread counts, and direction based on the message text.

PostgreSQL stores the message, file links and bytes in one transaction. Sending the same client message ID with the same content returns the original receipt. A different payload with that ID returns HTTP 409. The direct pair and conversation membership govern access to conversation and attachment endpoints. A shared parcel document remains a link to a specific original version. Opening it checks membership and the same feature permission used by Office.

SignalR sends a content-free change notification after commit. Its same-origin long-polling transport uses the existing browser session and applies CSRF checks to unsafe requests. The browser fetches committed messages after its last loaded position on notification and after reconnect, and periodically checks for missed updates. Earlier history is available in pages.

Use `./scripts/Verify-Stage18.ps1` for disposable PostGIS and browser checks. [ASP.NET Core SignalR JavaScript client](https://learn.microsoft.com/en-us/aspnet/core/signalr/javascript-client)

## Verification

Three browser scenarios passed on a fresh disposable database. Separate staff sessions exchanged Arabic messages, downloaded and compared the original PDF bytes, and displayed the quoted reply. The recipient saw an unread marker, reconnected to SignalR after going offline, and received the message sent during the interruption. Replaying the same multipart payload returned the original ID and one stored message. Reusing the ID with different text returned HTTP 409.

The third account received HTTP 404 on the conversation and attachment URLs. A staff member in a separate conversation could see the shared-document link but received HTTP 404 when opening it without access to the original parcel document. The sender could download that version. The read-only inbox and active directory check also passed. The baseline sign-in and 96 scope and action checks passed. The local browser capture is stored at `.local/stage18-review/chat-inbox.png`.

After space was freed on C: and Docker Desktop was started, the migration, API and web images built in sequence. The local development database applied the DirectMessages migration. The API health and sign-in endpoints returned HTTP 200. Five browser smoke checks passed on the built stack, covering the inbox, active directory and live SignalR connection, Office map controls, the Shapefile workspace, the PostGIS reference and Chromium PDF output. The production smoke checked the inbox without sending messages into the local development database.

Mustafa authorized Stage 19.
