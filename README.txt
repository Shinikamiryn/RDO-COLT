RDO-COLT
Red Dead Online Custom Online Lobby Tool
========================================

Play Red Dead Online in a private lobby with friends, alone, or in public.
Works on Windows 10 and 11. Nothing to install: just open RDO-COLT.exe.

If Windows shows "Windows protected your PC", it is because the app is not
signed. Click More info > Run anyway if you trust where you got it.


START PLAYING
-------------
1. Pick where to play in the list on the left:
     Public        normal Red Dead Online with everyone else
     Solo          just you; a new random code is made every time
     Your lobbies  you and anyone who has that lobby's code
2. Click Start Game.

Apply sets your choice without starting the game.


PLAY WITH FRIENDS
-----------------
You:
1. Click New lobby, give it a name, and click Create.
2. Click Copy invite and send it to your friends.

Your friends:
3. Open RDO-COLT, click Join with an invite, and paste it.

Everyone:
4. Pick the lobby and compare the Friend check words. They must be the same.
   If they are not, send a new invite.
5. Click Start Game.


LOBBY BUTTONS
-------------
Copy invite       copies an invite to send to friends
Desktop shortcut  makes an icon that sets this lobby and starts the game
Edit              change the name, lobby code or notes
New code          makes a new code, to shut out people who have the old one
Delete            removes the lobby from your list

After changing a code, send everyone a new invite.


GOING BACK TO PUBLIC
--------------------
With "Go back to public a minute after I close the game" ticked, RDO-COLT
switches you back by itself. It has to stay open for this. If you close its
window while you play, it waits in the tray, near the clock.

Untick it to stay in your lobby until you pick Public yourself.

If you switch while the game is open, close and reopen the game. The new
choice is kept for that next start.


IF SOMETHING GOES WRONG
-----------------------
Game not found
  Click Change folder and pick the folder that contains RDR2.exe.
Windows blocked access to the game folder
  Close RDO-COLT, right-click it, and choose Run as administrator.
You and a friend are not in the same lobby
  Compare the Friend check words, then both restart the game.
The app says your lobby "is no longer set"
  Something else changed the lobby file. Click Set it again.
A desktop shortcut stopped working
  RDO-COLT was moved. Make the shortcut again.


FRIENDS ON THE OLD RDO LOBBY MANAGER
------------------------------------
They can still join. Give them your lobby code (click Show) and the Lines
number (Edit > Advanced). Both must match exactly. Lines is not a number of
players. If it still does not work, have them click Go Public in the old tool
and then set the lobby again.


GOOD TO KNOW
------------
- Anyone with the lobby code can join, so only share it with people you trust.
- RDO-COLT cannot kick players, limit how many join, or show who is online.
- It changes one game file, x64\data\startup.meta, and never touches the
  running game. Rockstar does not officially support this, so use it at your
  own risk. A game update could stop it from working.


FILES
-----
RDO-COLT.exe             the app, and the only file to share with friends
RDO-COLT.settings.json   your lobbies and codes. Do not share it.
                         Keep it next to the app if you move it.
