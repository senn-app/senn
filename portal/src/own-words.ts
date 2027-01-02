// The words that only the page for somebody's own server says. What both pages say is in words.ts.
export const ownWords = {
  // Before the page starts, or where scripts do not run.
  preview: 'This page does not work here. Open the file in a browser such as Chrome, with JavaScript turned on. On an iPhone or iPad, open it on a computer instead.',
  about: 'Private, and not for posting. It shows what Senn saw at the time below, and does not change by itself.',

  // After a tap on an answer.
  typeIt: 'This page sends nothing. To answer, run this command on the server, with the account that Senn runs with:',
  copy: 'Copy the command',
  copied: 'Copied.',
  notCopied: 'The browser did not allow it. The command is selected, so you can copy it yourself.',
  holdCopy: 'Hold your finger on the command, then tap Copy.',
  reason: 'To give a reason, add --why and your words in quotes.',
  countsLater: 'It counts the next time Senn looks. To look now, run senn checkup there, and then get this page again.',
  tapped: 'You tapped an answer here. It counts only when you run its command on the server.',
  noLine: 'This page has no command for an answer to this one.',
  leaves: 'A tap here sends nothing. An answer counts when you run its command on the server.',

  // The findings that stand behind no number.
  others: 'Also found',
  othersNote: 'None of these is a question now.',
  kinds: {
    secrets_in_wrong_place: 'Secrets where they should not be',
    too_much_privilege: 'Too much privilege',
    too_much_reachable: 'Too much can be reached',
    silent_expiry: 'Ends without a warning',
    quiet_failure: 'Fails without a word',
    out_of_date: 'Out of date',
    no_way_back: 'No way back',
    housekeeping: 'Housekeeping',
    could_not_see: 'What we could not see',
  },
} as const;
