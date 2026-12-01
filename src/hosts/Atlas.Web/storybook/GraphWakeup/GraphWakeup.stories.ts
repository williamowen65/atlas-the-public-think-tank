import type { Meta, StoryObj } from '@storybook/sveltekit';
import GraphWakeupNotice from '../../src/lib/components/GraphWakeupNotice.svelte';

const meta = {
  title: 'Components/GraphWakeup',
  component: GraphWakeupNotice,
  parameters: {
    layout: 'centered',
    docs: {
      description: {
        component:
          'Isolated preview of the Discovery slow-load and database-resuming visuals. These stories use fixed fixture messages and do not call Atlas.Api or require the database to pause.',
      },
    },
  },
  argTypes: {
    message: { control: 'text' },
    databaseResuming: {
      control: 'boolean',
      description: 'Shows the known free-tier database-resume explanation and Support Atlas details.',
    },
  },
} satisfies Meta<typeof GraphWakeupNotice>;

export default meta;
type Story = StoryObj<typeof meta>;

export const SlowDiscoveryRequest: Story = {
  args: {
    message:
      'Loading is taking longer than usual. The server or database may be waking up. Please keep this page open.',
    databaseResuming: false,
  },
};

export const DatabaseWakingUp: Story = {
  args: {
    message:
      'The database for this site is waking back up. Please try again in about one minute.',
    databaseResuming: true,
  },
};
