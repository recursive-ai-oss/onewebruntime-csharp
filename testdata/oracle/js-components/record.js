// Records what the elements fire, with the helpers the trace runner injects before page scripts.
owrRecord(document.getElementById("card"), ["count-change"], { label: "card" });
owrRecord(document.getElementById("tabs"), ["tab-container-change", "tab-container-changed"], { label: "tabs" });
owrRecord(document.getElementById("tab-two"), ["click", "focus"], { label: "tab-two" });
owrRecord(document.getElementById("name"), ["beforeinput", "input"], { label: "name" });
