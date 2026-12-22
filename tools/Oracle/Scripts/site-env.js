// Run before a page's own scripts, in both engines and while recording, so that addresses and markup built from random
// numbers come out the same in every load.
(function () {
  var state = 0x2545f491;
  function next() {
    state ^= state << 13;
    state ^= state >>> 17;
    state ^= state << 5;
    return state >>> 0;
  }
  Math.random = function random() { return next() / 4294967296; };
  if (typeof crypto !== "undefined" && crypto) {
    try {
      crypto.getRandomValues = function getRandomValues(array) {
        var bytes = new Uint8Array(array.buffer, array.byteOffset, array.byteLength);
        for (var i = 0; i < bytes.length; i++) { bytes[i] = next() & 255; }
        return array;
      };
      crypto.randomUUID = function randomUUID() {
        return "xxxxxxxx-xxxx-4xxx-8xxx-xxxxxxxxxxxx".replace(/x/g, function () { return (next() & 15).toString(16); });
      };
    } catch (e) { }
  }
})();
