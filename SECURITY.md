# Reporting a security concern

Use the repository's **Security** tab to report a concern privately if the private reporting option is available. Otherwise, open an issue asking for a private contact channel. Keep the public message free of reproduction details, credentials and private content.

## Trust boundaries

- TaskChoir has no remote control listener. It launches local clients only for confirmed live sessions.
- Only use executables, working folders and API endpoints you trust. A local process can inherit environment variables. Review the permissions of your installed clients separately.
- Inputs, answers, workspace paths and role text are saved as plain text in the selected history folder. Shared or synced folders may expose them to others. The optional copy operation leaves the original records in place. Protect both locations and your Windows account. Stored API keys use Windows per-user data protection.
- A team template can contain adversarial instructions in ordinary text. Review these instructions before assigning a team. Importing a template cannot set executable paths, API URLs, keys or launch actions.
- A review, relay or synthesis transfers earlier outputs to other members. Treat external answers as untrusted. Do not put confidential material in prompts or attachments unless each selected provider is authorized to receive it.
- Exported reports may include private information. Examine the text before sharing. The Windows executable is unsigned. Compare its ZIP checksum against the one on the release page.
