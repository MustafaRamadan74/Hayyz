# Stage 12 · Workspace interface

Mustafa authorized Stage 12. App Router directs an authenticated account to its authorized Editor, Office, Review or Admin work area. The workspaces use the scoped API for parcel details, map features, review requests and accounts. The Editor can save the sample parcel's project name as a review draft without changing the approved record.

The browser starts in English and dark mode. Separate cookies store language, theme and each role's map width. The root document sets language and direction before the client controls load. Mixed Arabic and English values use Arabic direction whenever an Arabic letter is present. English-only values and technical identifiers read left to right. The OpenLayers map keeps its projected coordinate system and screen orientation in both languages.

The Editor starts with a 70% map pane. Office, Review and Admin start with a 30% map pane. Users can drag or use keyboard controls to resize the panes. Narrow layouts use native modal drawers for details and navigation. Dark and light maps show the approved boundaries, the local sample CAD outline and distinct proposed and snap markers in the Editor style preview. [W3C bidirectional markup guidance](https://www.w3.org/International/questions/qa-html-dir) · [W3C splitter pattern](https://www.w3.org/WAI/ARIA/apg/patterns/windowsplitter/)

## Acceptance

The isolated integration run passed the previous sign-in test, 96 scope/action checks and nine Stage 12 browser tests. All four accounts reached the authorized workspace with its default map share. The Office account was routed away from Administration. The pointer, keyboard and reload tests verified pane sizing and its saved value.

The browser pasted and saved District A قطعة MU 20, قطعة MU 20 and MU 20 West in a real review draft and verified each base direction. The English draft reloaded from PostgreSQL, and the original approved value remained separate. Changing direction while editing preserved the caret. English and dark mode were the defaults, and language and theme persisted independently across reload.

At a 1440 px desktop width, the dark and light maps rendered the four distinct approved, CAD, proposed and snap styles. At 390 px, the Arabic layout opened both drawers and restored keyboard focus after Escape without horizontal overflow. The three reference tests and production map and drawer tests passed. Office downloaded a valid PDF for the mixed-direction approved parcel.

The development stack now serves the Stage 12 web image locally. Browser captures are stored under .local/stage12-review. Stage 12 is ready for owner review.

Mustafa authorized Stage 13.
