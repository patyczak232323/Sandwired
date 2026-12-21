# Cloud, sharing and the gallery

[Po polsku](cloud.pl.md)

Sandwired works without an account and without a connection. Everything on this page is optional.

## Gallery

GALLERY in the main menu shows projects other people made, with their pictures and descriptions. You can look around, search and open a copy without an account. A copy is saved among your own projects, so you can change it as you like; the original stays as it was.

To add your own project, press SHARE next to it, write a title and a description, take up to four pictures and press PUBLISH IN THE GALLERY. TAKE A PICTURE opens the project so you can set up the view. On a computer you can also put PNG or JPG files into the project's `Exports` folder. The first project of a new author appears after a person has looked at it. Publishing under the same title again replaces the older version.

## Links

SHARE > MAKE A LINK gives an address you can send to anyone. It opens a page with a button that starts the project in the browser, and a code like `ABCD-EFGH` to type in GALLERY > Link or code. Whoever opens it gets a copy of the project as it was when you made the link.

## Saving in the cloud

In CLOUD you choose which projects are kept in the cloud. They are sent after every change and appear wherever you sign in. Projects are always saved on your computer first, so nothing waits for the connection.

If a project was changed in two places at once, both versions stay: the one from the cloud gets "(cloud)" in its name. The cloud keeps the last 10 versions of a project, and deleted projects for 30 days.

## Account

A name and a password, no e-mail. When you create an account you see a recovery code once; it is the only way back in if you forget the password. CLOUD > DELETE ACCOUNT removes the account and everything it saved or shared.

Limits: 2 MB per project, 100 projects and 50 MB per account.

## What is sent

Nothing goes to the cloud until you open the gallery, enter a code or sign in. After that:

- projects you turn on in CLOUD, share or publish: their circuits, tests and the program files of their ROMs, the title, the description and the pictures you chose,
- your name and password. The server stores the password only as an Argon2 hash,
- your IP address, as with any website. The server uses it to limit abuse.

The connection is always encrypted. Projects from other people are checked before they are saved: they can only contain circuits and data, never programs that run on your computer. If one has a [PORT](port.md) chip, Sandwired warns you before opening it.

The server is at `https://nea.ovh/api/sandwired/`. CLOUD > OTHER SERVER (when signed out) lets you use a different one.
