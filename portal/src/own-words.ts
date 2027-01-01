// The words that only the page for somebody's own server says. What both pages say is in words.ts.
export const ownWords = {
  about: 'Private, and not for posting. It shows what Senn saw at the time below, and does not change by itself.',

  // After a tap on an answer.
  typeIt: 'This page sends nothing. To answer, type this line on the server, with the account that Senn runs with:',
  copy: 'Copy the line',
  copied: 'Copied.',
  notCopied: 'The browser did not allow it. The line is marked now, so that you can copy it yourself.',
  reason: 'To give a reason, add --why and your words in quotes.',
  tapped: 'You tapped an answer here. It counts only when you type its line on the server.',
  noLine: 'This page has no line for an answer to this one.',
  leaves: 'A tap here sends nothing. An answer counts when you type its line on the server.',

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
