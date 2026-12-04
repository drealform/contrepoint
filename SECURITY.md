# Security policy

## Reporting a vulnerability

Report it privately: on this repository's **Security** tab, choose **Report a vulnerability**. Please do not open a
public issue, pull request or discussion for it.

Include what you found, how to reproduce it, and which version and platform (Windows, Linux or macOS; VS Code, a
VS Code fork, or Visual Studio) you used. You can expect a first answer within a week. Contrepoint is maintained by
one person, so a fix can take longer; you will hear how it is going, and you are credited in the release notes unless
you ask not to be.

## What counts

Anything that breaks the promises in the README's [Security and trust](README.md#security-and-trust) section, for
example:

- an API key that reaches a file, a log, a URL, a command line or any host other than the profile's provider;
- code or prompts sent anywhere the README does not list;
- a way to make the app or the editor extension run code or change files the user did not ask for;
- a release file that does not match its `checksums.sha256` entry or its build attestation.

What a model writes into your workspace at your request is not a vulnerability by itself: review every change before
you apply it (see the README's [No warranty](README.md#no-warranty-no-guaranteed-support) section).

## Supported versions

Only the latest release gets security fixes.
