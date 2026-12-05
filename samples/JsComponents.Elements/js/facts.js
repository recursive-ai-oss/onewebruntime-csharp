// Facts a trace reads (and the sample's tests compare with what C# sees through the proxies).
const greetingFacts = () => {
  const greeting = document.getElementById("greeting");
  if (!greeting || !greeting.shadowRoot) return null;
  return { who: greeting.shadowRoot.querySelector(".who").textContent, count: greeting.shadowRoot.querySelector(".count").textContent };
};

window.__facts = () => {
  const card = document.getElementById("card");
  const tabs = document.getElementById("tabs");
  const status = document.getElementById("status");
  const shadow = card.shadowRoot;
  const tabShadow = tabs.shadowRoot;
  return {
    card: {
      count: card.count, step: card.step, heading: card.heading, theme: card.theme,
      countAttribute: card.getAttribute("count"),
      value: shadow ? shadow.querySelector(".value").textContent : null,
      headingText: shadow ? shadow.querySelector("header").textContent.trim() : null,
      light: [...card.children].map((c) => c.localName + (c.id ? "#" + c.id : "") + (c.slot ? "[slot=" + c.slot + "]" : "")),
    },
    tabs: {
      selected: tabs.selectedTabIndex,
      activeTab: tabs.activeTab ? tabs.activeTab.id : null,
      selectedAttributes: [...tabs.querySelectorAll('[role="tab"]')].map((t) => t.getAttribute("aria-selected")),
      hidden: [...tabs.querySelectorAll('[role="tabpanel"]')].map((p) => p.hidden),
      shadow: tabShadow ? [...tabShadow.querySelectorAll("slot")].map((s) => s.name + ":" + s.assignedNodes().length) : null,
    },
    greeting: greetingFacts(),
    status: status.textContent,
    name: document.getElementById("name").value,
  };
};
