# Details on your answers

Exact rules, port cases and the table of all rules for [your answers](answers.md).

## Listing answers

`senn answers` lists every answer that holds or is asked again. Those that were put away are counted below. When it cannot read one of the folders or a record, it says so and lists nothing.

## When an answer stops holding

The note says when you answered, what it was then and what it is now. Answer again to accept the new state.

A question that waits for your answer again stands under "Yours to decide" with your old answer and your reason, also when we rate it low.

When you answer, the reply names what can still bring this finding back. A disk that is 97 % full comes back at 100 % and not at 91. When nothing can, the reply says so.

An answer has no end date. Apart from such a change, it stops counting in two cases:

- The finding is gone. Its answer is put away, and the note says so once, with what you answered. If the same thing comes back later, we ask you again.
- The answer is older than the day we first saw its finding. Then our own record was damaged, or is from another version of Senn, and nobody can say whether the finding was gone in between. The answer stays where it is. If an older Senn ran after a newer one, use the newer one again.

## A port

Your answer is for one port on one address, and for the program that listens there.

- **We cannot see the program.** Then the reply says that your answer is for the port and the address. When we see a program there later, we ask once more and show your old answer. That question stays until you answer it, also when we rate the port low.
- **We could see the program and cannot any more.** Your answer holds, and its line under "What you told us" says so.
- **Another account has the port now.** The kernel tells everybody which account opened a port, also when we do not see the program. When it is another one than at your answer, something else has the port, and we ask again, also when it has the same name. We ask too when a second account opens the same number beside the first. Your answer holds again when the first program is back on its port. When it is the same account and we do not see the name, it can still be the same program, and your answer holds. So another program of the same account is no question until somebody sees its name. When we could not read the account, now or at your answer, that asks nothing.
- **It was a port of a network device.** WireGuard and vxlan devices of the kernel hold a port without a program. When the sentence that you said yes to names such a device, and none of those it names is up any more, we ask again, as long as no program has the port. A new device asks nothing, and neither does another port beside it. When we could not read which devices there are, your answer holds.
- **No program holds the port any more.** Only root on the server itself can see that. Then we ask again, because your answer was for the program: "Then: postgres. Now: no program that we found." It is the same the other way round, when you answered for a port without a program and one listens there now.
- **It started again with another number, and we cannot see it.** The system picks the number, and only root sees every program. So we call a program gone only when no port without a name on the same address can be its: each of them was opened by another account. Else its line says that we could not check it again, and your answer stays. The port without a name is a question of its own, until a visit sees whose it is.
- **Two accounts have a program with the same name.** For a port with a number that the system picked, these are two findings, whoever looks, and each has its own answer. Two programs of one account with the same name are one finding when we see both.
- **We see its name on one visit and not on the next.** The last name we saw counts. A visit without a name takes no question away, and your answer holds. It says which program an earlier visit saw, on which day, and that it could not see it itself. A port that nobody answered is rated by what the visit sees. So the port of a tunnel, which is no question for who sees its program, is one for who does not. When you answer after such a visit, your answer is for the last name.
- **The port is at another address, or a container has it now.** That is a new finding. The note shows what you answered before, for which program and with your reason, until you answer the new one. So long it is a question, also when we rate it low. When the new finding has an answer that holds, the note names the old one once. When the port was open all the time, the old finding is not listed as gone. The new one says what an earlier note called it.
- **Docker publishes the port.** Your answer is for the container's name, the port and the name of its image. Postgres 16 to postgres 17 asks nothing. Postgres to nginx asks again, also when the container keeps its name. That is also true of an answer from before Senn looked at the name: its file has the image. When Docker names only the id of an image, there is nothing to compare, and your answer holds. When it named only an id as you answered, your answer is for the first name we see after that.
- **We could read Docker and cannot this time.** The finding stays as it was, and so does your answer. Only when we see that another program has the port, that is a new finding.
- **The system picked the number.** A program that asks for no number of its own gets one from the range in `/proc/sys/net/ipv4/ip_local_port_range`, and another one after its next start. For a UDP port in that range, from 32768 on, your answer is for the program and for as many ports as it had then, whatever their numbers are. When the numbers are others now, the note says which ones they were. When the program has more of them than at your answer, we ask again and show the old one. A number below 32768 is one that people choose, and so is one that is known for something, like 41641 for Tailscale. Your answer for such a port is for that number. When we do not see the program, your answer is for the number. WireGuard without a port in its settings gets such a number too. As root we go by its device, when there is only one.

Some ports raise no question: 22, 80 and 443, those in the private network, and those that only this server gets to. There is nothing to answer about them. When a new one appears, or another program holds one of them, the note says so under "Since the last visit".

We look back 30 visits at most: for a port or a site to the last one that could see it, for a program to the last one that saw a name. When we cannot tell whether a port is new, one line says so. When we found no name, none does.

## What counts for each rule

Where the table names steps ("10, 50 or 200"), only reaching a higher one counts. Of a list, such as the host ports of an app, only what is new in it counts. A new title, a new version of an image or a new date is no change, and neither is something we could not see this time. What we did not know at your answer is none either, apart from [the program of a port](#a-port).

| Rule | About | We ask again when |
|---|---|---|
| R-REACH-01 | A data store's or admin port that is open | another program listens there, or none; another account opens it |
| R-REACH-02 | Another port that is open | another program listens there, or none; another account opens it; it holds more such ports than now; the device it may belong to is not up any more |
| R-REACH-03 | A port that Docker publishes | it is published on another address too; its container runs another image |
| R-REACH-04 | An app on the server's own network or with a host port | it starts or stops using the server's own network; it opens another host port; its host ports open on another address too |
| R-REACH-05 | A namespace without a network policy | the apps in it reach 3, 10 or 30 |
| R-PRIV-01 | A container with power over the server | it may do something on the server that it could not do before |
| R-PRIV-02 | A container set to run as root | Nothing. Which name or number the setup gives root does not count. |
| R-PRIV-03 | A container that does not declare a non-root user | Nothing. No detail of this finding counts. |
| R-PRIV-04 | An account in a group as good as root | Nothing. The group and the account are what the finding is. Another one is another finding. |
| R-PRIV-05 | The account of the web server | it works as another account; its account is in another admin group |
| R-PRIV-06 | Containers without a user | the containers without a user reach 3, 10 or 30 |
| R-SECRET-01 | A file with a secret that others can read | other accounts than before can read it; it has another owner |
| R-EXP-01 | A certificate that ends soon | it has ended |
| R-EXP-02 | The certificate on port 6443 | it has ended |
| R-QUIET-01 | Flux is paused, not ready, or takes too long | it goes from paused to not ready or to taking too long, or back, or it took too long before and now it fails |
| R-QUIET-02 | A container in trouble | it starts to crash all the time, cannot get its image, or gets it and then restarts often; its restarts reach 100 or 1000 |
| R-QUIET-03 | A service that failed | Nothing. No detail of this finding counts. |
| R-UPD-01 | Security updates that wait | the security updates reach 10, 50 or 200 |
| R-UPD-02 | Other updates that wait | the updates reach 100 or 300 |
| R-UPD-03 | A restart that is due | Nothing. No detail of this finding counts. |
| R-UPD-04 | Automatic security updates | they are switched off or on |
| R-UPD-05 | Updates from Ubuntu's extended support | the security updates reach 10, 50 or 200 |
| R-HOLE-01 | A container whose image has known holes with a fix | the critical holes with a fix reach 3, 10 or 30; the high ones with a fix reach 10, 50 or 200; the last critical hole is fixed and high ones are left |
| R-BACK-01 | Data without a sign of a backup | its volumes reach 3, 10 or 30 |
| R-BACK-02 | Containers without a health check, or with one only for their start | the containers without a health check while they run reach 3, 10 or 30 |
| R-HOUSE-01 | A disk that fills up | it is 91, 95 or 100 % full |
| R-HOUSE-02 | Unused Docker images | it takes up 20, 50 or 100 GB |
| R-HOUSE-03 | Volumes and stopped containers nobody uses | the volumes reach 3, 10 or 30; the stopped containers reach 3, 10 or 30 |
| R-BLIND-01 | A place we could not see | Nothing. Why we could not look changes from visit to visit, and it stays a place we could not see. |
