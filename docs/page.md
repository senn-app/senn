# The page of your server

`senn view --html` prints the last visit as a page for the browser on your computer: the questions that wait for you, the numbers, everything we found, and the map of what can reach what. It is one file. It opens with a double click, needs no network and sends nothing.

Your browser has to be Safari 16.4, Firefox 125 or Chrome 93, or newer.

The page is for a computer. On an iPhone, Files opens it only as a preview, and that shows our logo and nothing else. On an Android phone, open it with Chrome. Its own HTML Viewer does not show the page.

It shows the last visit and what you answered since then. For a newer one, run `senn checkup` first and get the page again.

## Get it

Type this on your own computer, with your account and your server in it. For Windows, see [below](#on-windows). If your own account runs Senn:

```
ssh you@your-server .local/bin/senn view --html > senn.html
```

If root runs it, and you can sign in as root:

```
ssh root@your-server /usr/local/bin/senn view --html > senn.html
```

Keep the path like this. Without it the server may not find Senn, and with `~/` your own computer would put its own home folder there.

The first thing that `>` does is to empty an older `senn.html`. To keep that one, take another name.

If a sentence appears, there is no page, and the sentence says why. To be sure that Senn printed all of the page, type `echo $?` right after it. It has to say 0. A full disk on your own computer can still cut the file off.

If root runs Senn and nobody can sign in as root, make the file on the server. Sign in, type `sudo -i`, and then this, with your account in place of `you`:

```
(umask 077; senn view --html > /root/senn.html) &&
install -m 600 -o you /root/senn.html /home/you/senn.html &&
rm /root/senn.html
```

Then on your own computer:

```
scp you@your-server:senn.html . &&
ssh you@your-server rm senn.html
```

## On Windows

The same line should work there, in PowerShell and in the command window. We have not tried it on a real Windows yet. In PowerShell, type `$LASTEXITCODE` in place of `echo $?`.

If nobody can sign in as root, make the file with the three lines above. The PowerShell that comes with Windows does not know `&&`, so copy it with these two:

```
scp you@your-server:senn.html .
ssh you@your-server rm senn.html
```

Type the second line when the first one is through.

## If the page shows only a sentence

> Something stands before this page in the file, such as a line that the server prints when you log in. So the rules of the page do not hold, and it shows nothing. Take that away, and get the page again.

The first line of `senn.html` shows what it is. Mostly it comes from `~/.bashrc` on the server. Let it print only in a terminal, where somebody types:

```
if [ -t 1 ]; then
  echo "Welcome back"
fi
```

Then get the page again.

> This page did not arrive whole. Get it again.

The connection broke off, or your disk was full. Senn on the server is fine.

## Keep it to yourself

**The file tells what is open on your server.** It also has the names of your apps and the reasons that you typed. We remove what looks like a password. We cannot know them all. So do not put it on a web server or into a chat, and delete it when you are done.

Other accounts on the same computer may be able to read it. On your own Linux or Mac, type `chmod 600 senn.html`. On the server, `umask 077` before it, as above, does the same.

## What it does not show

- What plugins say in the note, such as the news about a newer Senn.
- [The second opinion](second-opinion.md).
- What can be undone, and how.

These are in the full note. With very many findings the page leaves some out, never a question, and says how many. When a visit is more than a page can take, Senn prints no page and says so. The full note is in the data folder, and it names the files that have the rest.

Beside a question the page shows the command for your answer. You type it on the server yourself. If Senn runs with `--data DIR` there, add that to the command.
