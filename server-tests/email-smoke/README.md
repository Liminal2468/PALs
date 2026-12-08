# Email sender smoke tests

These commands contact AWS SES and are never run by builds or automated tests.
The password-reset smoke sends only to the fixed, user-approved test address
`reighlyt05@gmail.com`; its `shrededkey` value is intentionally invalid and
cannot change an account password.

Run from the repository root only when a real email send is intended:

```sh
PALS_EMAIL_SEND_CONFIRM=1 \
PALS_PASSWORD_RESET_SMOKE_CONFIRM=1 \
SENDER_EMAIL=noreply@noteriety.top \
AWS_REGION=ap-southeast-2 \
dotnet run --project server-tests/email-smoke/EmailSenderSmoke.csproj -- --send-invalid-password-reset-smoke
```

The AWS SDK must have credentials configured in its normal credential chain.
Do not pass a recipient to this command; the recipient and invalid test link
are fixed in the smoke harness.
