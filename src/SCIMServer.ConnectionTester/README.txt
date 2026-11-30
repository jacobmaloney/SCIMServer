SCIM Connection Tester
======================

Tests a connection from THIS machine to a SCIM system, one layer at a time
(name lookup, network, certificate, sign-in, then the SCIM calls), and writes
a report you can send back. Nothing is installed and nothing is changed on
the target system: it only reads.

Run it on the machine that has the problem (the server that runs the sync),
not on a workstation. The answer is only true for the machine it ran on.


How to run it
-------------
1. Copy this folder to the server.
2. Open plan.json in Notepad and check the addresses. Do NOT put the secret
   (token, password or client secret) in this file.
3. Double-click ScimConnectionTester.exe.
4. Type the secret when asked. It is not shown and not saved.
5. Wait for "Report written". A slow system can take several minutes.
6. Send back the file that ends in .json. The .txt file is the same report
   in a form you can read.

No plan.json? Run the program anyway and it asks the questions.


What is in the report
---------------------
- Each step, whether it passed, how long it took and what the server said.
- This machine's name, Windows version, time zone and whether a proxy was used.
- The addresses and the client id from plan.json.

What is NOT in the report
-------------------------
- The secret you typed, and the access token the server issued.
- The contents of any record. Lists of people are shown as attribute names
  and value kinds only, for example "displayName": "(text, 14 characters)".
  (Only if plan.json sets "hideRecordContents" to false are contents kept.)
- Cookies.

You can open the .txt file and check this before sending anything.


Reading the result
------------------
PASS   the step worked.
WARN   it worked, but something will trouble a product that connects here.
FAIL   it did not work. The first FAIL is where the problem is; the lines
       under it say what the server or the network answered.
SKIP   not run, because an earlier step it depends on failed.


Other ways to start it (Command Prompt)
---------------------------------------
ScimConnectionTester.exe other-plan.json    use a different plan file
ScimConnectionTester.exe --new-plan         write an empty plan.json
ScimConnectionTester.exe --no-pause         do not wait for Enter at the end
ScimConnectionTester.exe --help

For an unattended run, set the environment variable SCIM_TEST_SECRET instead
of typing the secret. Exit code: 0 passed, 1 warnings, 2 failed, 3 could not
start.
